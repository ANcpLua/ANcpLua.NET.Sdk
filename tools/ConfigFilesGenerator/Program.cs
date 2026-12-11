using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Basic.Reference.Assemblies;
using Meziantou.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging.Core;
using NuGet.Packaging.Signing;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

const int CompilerAnalyzerConfigGlobalLevel = 40;

// Written above a rule of a curated file that the generator sees for the first time. The rule-set
// tests fail on a severity line without a "# Fix:" or "# Off:" comment, so the line cannot be
// switched on without naming its text fix.
const string UncuratedRuleComment = "# Off: Not curated yet (docs/specs/shared-rule-set.md).";

const string DefaultBannedSymbols = """
    # DateTime - use TimeProvider.System.GetUtcNow()
    P:System.DateTime.Now;Use TimeProvider.System.GetUtcNow() instead
    P:System.DateTime.UtcNow;Use TimeProvider.System.GetUtcNow() instead
    P:System.DateTimeOffset.Now;Use TimeProvider.System.GetUtcNow() instead
    P:System.DateTimeOffset.UtcNow;Use TimeProvider.System.GetUtcNow() instead

    # NOT banned: SemaphoreSlim (valid for async), lock keyword (can't ban)
    P:System.IO.FileSystemInfo.CreationTime;Use CreationTimeUtc instead
    P:System.IO.FileSystemInfo.LastAccessTime;Use LastAccessTimeUtc instead
    P:System.IO.FileSystemInfo.LastWriteTime;Use LastWriteTimeUtc instead

    M:System.IO.File.GetCreationTime(System.String);Use GetCreationTimeUtc instead
    M:System.IO.File.GetCreationTime(Microsoft.Win32.SafeHandles.SafeFileHandle);Use GetCreationTimeUtc instead
    M:System.IO.File.GetLastAccessTime(System.String);Use GetLastAccessTimeUtc instead
    M:System.IO.File.GetLastAccessTime(Microsoft.Win32.SafeHandles.SafeFileHandle);Use GetLastAccessTimeUtc instead
    M:System.IO.File.GetLastWriteTime(System.String);Use GetLastWriteTimeUtc instead
    M:System.IO.File.GetLastWriteTime(Microsoft.Win32.SafeHandles.SafeFileHandle);Use GetLastWriteTimeUtc instead
    M:System.IO.File.SetCreationTime(System.String,System.DateTime);Use SetCreationTimeUtc instead
    M:System.IO.File.SetCreationTime(Microsoft.Win32.SafeHandles.SafeFileHandle,System.DateTime);Use SetCreationTimeUtc instead
    M:System.IO.File.SetLastAccessTime(System.String,System.DateTime);Use SetLastAccessTimeUtc instead
    M:System.IO.File.SetLastAccessTime(Microsoft.Win32.SafeHandles.SafeFileHandle,System.DateTime);Use SetLastAccessTimeUtc instead
    M:System.IO.File.SetLastWriteTime(System.String,System.DateTime);Use SetLastWriteTimeUtc instead
    M:System.IO.File.SetLastWriteTime(Microsoft.Win32.SafeHandles.SafeFileHandle,System.DateTime);Use SetLastWriteTimeUtc instead

    M:System.IO.Directory.GetCreationTime(System.String);Use GetCreationTimeUtc instead
    M:System.IO.Directory.GetLastWriteTime(System.String);Use GetLastWriteTimeUtc instead
    M:System.IO.Directory.GetLastAccessTime(System.String);Use GetLastAccessTimeUtc instead
    M:System.IO.Directory.SetCreationTime(System.String,System.DateTime);Use SetCreationTimeUtc instead
    M:System.IO.Directory.SetLastAccessTime(System.String,System.DateTime);Use SetLastAccessTimeUtc instead
    M:System.IO.Directory.SetLastWriteTime(System.String,System.DateTime);Use SetLastWriteTimeUtc instead

    F:System.StringComparison.InvariantCulture;Do you mean Ordinal?
    F:System.StringComparison.InvariantCultureIgnoreCase;Do you mean OrdinalIgnoreCase?
    P:System.StringComparer.InvariantCulture;Do you mean Ordinal?
    P:System.StringComparer.InvariantCultureIgnoreCase;Do you mean OrdinalIgnoreCase?

    M:System.Enum.TryParse(System.Type,System.String,System.Object);Use an overload with a ignoreCase argument
    M:System.Enum.TryParse(System.Type,System.ReadOnlySpan{System.Char},System.Object);Use an overload with a ignoreCase argument
    M:System.Enum.TryParse``1(System.String,``0@);Use an overload with a ignoreCase argument
    M:System.Enum.TryParse``1(System.ReadOnlySpan{System.Char},``0@);Use an overload with a ignoreCase argument

    M:System.Math.Round(System.Decimal);Use an overload with a MidpointRounding argument (auto-fix: AL1314)
    M:System.Math.Round(System.Decimal,System.Int32);Use an overload with a MidpointRounding argument (auto-fix: AL1314)
    M:System.Math.Round(System.Double);Use an overload with a MidpointRounding argument (auto-fix: AL1314)
    M:System.Math.Round(System.Double,System.Int32);Use an overload with a MidpointRounding argument (auto-fix: AL1314)
    M:System.MathF.Round(System.Single);Use an overload with a MidpointRounding argument (auto-fix: AL1314)
    M:System.MathF.Round(System.Single,System.Int32);Use an overload with a MidpointRounding argument (auto-fix: AL1314)

    M:System.Globalization.CultureInfo.#ctor(System.String);Use CultureInfo.GetCultureInfo

    T:System.Tuple`1;Use System.ValueTuple`1
    T:System.Tuple`2;Use System.ValueTuple`2
    T:System.Tuple`3;Use System.ValueTuple`3
    T:System.Tuple`4;Use System.ValueTuple`4
    T:System.Tuple`5;Use System.ValueTuple`5
    T:System.Tuple`6;Use System.ValueTuple`6
    T:System.Tuple`7;Use System.ValueTuple`7
    T:System.Tuple`8;Use System.ValueTuple`8
    """;

// Packages whose rules the shared rule set decides one by one.
HashSet<string> curatedAnalyzerPackages = new(StringComparer.OrdinalIgnoreCase)
{
    "Microsoft.CodeAnalysis.NetAnalyzers",
};

var rootFolder = GetRootFolderPath();
var msbuildProperties = LoadMsBuildProperties(rootFolder);
// A PackageReference without a version gets it from Central Package Management, as a build would.
// Without this the generator took the newest version on nuget.org, prereleases included, so an
// upstream release alone changed generated files (seen for Microsoft.CodeAnalysis.CSharp, 2026-12-10).
var centralPackageVersions = LoadCentralPackageVersions(rootFolder / "Directory.Packages.props");

// Pin SDK-injected analyzers to the versions declared in Version.props so the
// generator always refreshes the configs the SDK actually ships, regardless of
var injectedAnalyzerPackages = new (string PackageId, string PropertyName)[]
{
    ("Microsoft.CodeAnalysis.NetAnalyzers", "NetAnalyzersVersion"),
    ("ANcpLua.Analyzers", "ANcpLuaAnalyzersVersion"),
    ("Microsoft.CodeAnalysis.BannedApiAnalyzers", "BannedApiAnalyzersVersion"),
    ("AwesomeAssertions.Analyzers", "AwesomeAssertionsAnalyzersVersion"),
};

var injectedAnalyzerVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var (packageId, propertyName) in injectedAnalyzerPackages)
{
    var resolved = ResolveMsBuildProperty($"$({propertyName})", msbuildProperties);
    if (string.IsNullOrWhiteSpace(resolved) || ContainsUnresolvedProperty(resolved))
        throw new InvalidOperationException(
            $"Could not resolve {propertyName} from src/Build/Common/Version.props.");
    injectedAnalyzerVersions[packageId] = resolved;
}

var writtenFiles = 0;
await GenerateEditorConfigForCompilerAnalyzers().ConfigureAwait(false);
await GenerateEditorConfigForAnalyzers().ConfigureAwait(false);
await GenerateDefaultBannedSymbols().ConfigureAwait(false);
await GenerateBanSymbolsForNewtonsoftJson().ConfigureAwait(false);

Console.WriteLine($"{writtenFiles} configuration files written");
if (writtenFiles > 0)
{
    using var diffProcess = Process.Start("git", "--no-pager diff --color");
    await diffProcess.WaitForExitAsync().ConfigureAwait(false);
}

return 0;

async Task GenerateEditorConfigForCompilerAnalyzers()
{
    var configurationFilePath = rootFolder / "src" / "Config" / "Compiler.editorconfig";
    var rules = new HashSet<AnalyzerRule>();
    foreach (var assembly in await GetCompilerAnalyzerReferences().ConfigureAwait(false))
    foreach (var type in GetLoadableTypes(assembly))
    {
        if (type.IsAbstract || type.IsInterface) continue;
        if (!typeof(DiagnosticAnalyzer).IsAssignableFrom(type)) continue;
        if (Activator.CreateInstance(type) is not DiagnosticAnalyzer analyzer) continue;
        foreach (var diagnostic in analyzer.SupportedDiagnostics)
            rules.Add(new AnalyzerRule(diagnostic.Id,
                diagnostic.Title.ToString(CultureInfo.InvariantCulture).Trim(), diagnostic.HelpLinkUri,
                diagnostic.IsEnabledByDefault, diagnostic.DefaultSeverity,
                diagnostic.IsEnabledByDefault ? diagnostic.DefaultSeverity : null));
    }

    var configuredRuleIds = GetRuleIdsConfiguredOutside(configurationFilePath);
    rules.RemoveWhere(rule => configuredRuleIds.Contains(rule.Id));

    if (rules.Count > 0)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# global_level controls precedence across multiple global AnalyzerConfig files.");
        sb.AppendLine("# Keep distinct values to avoid equal-level conflicts (which are ignored).");
        sb.AppendLine("is_global = true");
        sb.AppendLine(CultureInfo.InvariantCulture, $"global_level = {CompilerAnalyzerConfigGlobalLevel}");

        var currentConfiguration = GetConfiguration(configurationFilePath);

        if (currentConfiguration.Unknowns.Length > 0)
            foreach (var unknown in currentConfiguration.Unknowns)
                sb.AppendLine(unknown);
        else
            sb.AppendLine();

        foreach (var rule in rules.OrderBy(static rule => rule.Id, StringComparer.Ordinal))
        {
            var currentRuleConfiguration = currentConfiguration.Rules.FirstOrDefault(r => r.Id == rule.Id);
            // The shared rule set is curated: a rule this file does not know yet stays off until
            // someone decides it (docs/specs/shared-rule-set.md).
            var severity = currentRuleConfiguration?.Severity;

            sb.AppendLine(CultureInfo.InvariantCulture, $"# {rule.Id}: {rule.Title}");
            var helpLink = NormalizeHelpLink(rule.Url, rule.Id);
            if (!string.IsNullOrEmpty(helpLink)) sb.AppendLine(CultureInfo.InvariantCulture, $"# Help link: {helpLink}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"# Enabled: {rule.Enabled}, Severity: {GetSeverity(rule.DefaultSeverity)}");

            if (currentRuleConfiguration?.Comments.Length > 0)
                foreach (var comment in currentRuleConfiguration.Comments)
                    sb.AppendLine(comment);
            else if (currentRuleConfiguration is null)
                sb.AppendLine(UncuratedRuleComment);

            sb.AppendLine(CultureInfo.InvariantCulture, $"dotnet_diagnostic.{rule.Id}.severity = {GetSeverity(severity)}");
            sb.AppendLine();
        }

        var text = NormalizeGeneratedText(sb);
        if (File.Exists(configurationFilePath))
            if (File.ReadAllText(configurationFilePath).ReplaceLineEndings("\n") == text)
                return;

        configurationFilePath.CreateParentDirectory();
        await File.WriteAllTextAsync(configurationFilePath, text).ConfigureAwait(false);
        Interlocked.Increment(ref writtenFiles);

        static string GetSeverity(DiagnosticSeverity? severity) => severity switch
        {
            null => "none",
            DiagnosticSeverity.Hidden => "silent",
            DiagnosticSeverity.Info => "suggestion",
            DiagnosticSeverity.Warning => "warning",
            DiagnosticSeverity.Error => "error",
            _ => throw new InvalidOperationException($"Severity '{severity}' is not supported")
        };
    }
}

HashSet<string> GetRuleIdsConfiguredOutside(FullPath configurationFilePath)
{
    var configuredRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var configRoot = rootFolder / "src" / "Config";
    if (!Directory.Exists(configRoot))
        return configuredRuleIds;

    // Path-scoped editorconfigs (no `is_global = true`) override rules only inside
    // their [glob] sections, not project-wide. Skipping them keeps the global
    // analyzer files authoritative for default severities; otherwise rules
    // relaxed only in tests/generated paths would disappear from the global file.
    var allEditorConfigs = Directory.EnumerateFiles(configRoot, "*.editorconfig", SearchOption.AllDirectories)
        .Select(FullPath.FromPath)
        .ToArray();
    var pathScopedConfigs = allEditorConfigs.Where(IsPathScopedEditorConfig).ToHashSet();

    foreach (var editorconfig in allEditorConfigs)
    {
        if (editorconfig == configurationFilePath)
            continue;

        if (pathScopedConfigs.Contains(editorconfig))
            continue;

        foreach (var rule in GetConfiguration(editorconfig).Rules)
            configuredRuleIds.Add(rule.Id);
    }

    return configuredRuleIds;
}

static bool IsPathScopedEditorConfig(FullPath filePath)
{
    if (!File.Exists(filePath))
        return false;

    // An editorconfig is path-scoped if it lacks `is_global = true`.
    // Global editorconfigs apply project-wide; path-scoped ones only
    // apply within their [glob] sections.
    foreach (var line in File.ReadLines(filePath))
    {
        var trimmed = line.Trim();

        // Ignore section headers
        if (trimmed.StartsWith('['))
            continue;

        var parts = trimmed.Split('=', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
            continue;

        // Check for exact key match to "is_global"
        if (!string.Equals(parts[0], "is_global", StringComparison.OrdinalIgnoreCase))
            continue;

        // Only return false if value is "true"
        if (string.Equals(parts[1], "true", StringComparison.OrdinalIgnoreCase))
            return false;
    }

    return true;
}

static async Task<Assembly[]> GetCompilerAnalyzerReferences()
{
    var sdkPath = await GetDotNetSdkPath().ConfigureAwait(false);
    var sdkCompilerAnalyzersPath = sdkPath / "Sdks" / "Microsoft.NET.Sdk" / "codestyle" / "cs";
    if (!Directory.Exists(sdkCompilerAnalyzersPath))
        throw new InvalidOperationException($"Cannot find compiler analyzers in '{sdkCompilerAnalyzersPath}'");

    var analyzerFiles = Directory.GetFiles(sdkCompilerAnalyzersPath, "*.dll", SearchOption.TopDirectoryOnly)
        .Where(f => !f.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
        .ToArray();
    if (analyzerFiles.Length == 0)
        throw new InvalidOperationException($"No analyzer DLLs found in '{sdkCompilerAnalyzersPath}'");

    return LoadAssembliesFromDisk(analyzerFiles,
    [
        sdkCompilerAnalyzersPath,
        sdkPath / "Roslyn" / "bincore",
        sdkPath,
    ]);
}

static async Task<FullPath> GetDotNetSdkPath()
{
    var sdkVersion = (await RunProcess("dotnet", "--version").ConfigureAwait(false)).Trim();
    var listSdks = await RunProcess("dotnet", "--list-sdks").ConfigureAwait(false);
    foreach (var line in listSdks.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (!line.StartsWith(sdkVersion + " ", StringComparison.Ordinal)) continue;
        var startIndex = line.IndexOf('[', StringComparison.Ordinal);
        var endIndex = line.IndexOf(']', startIndex + 1);
        if (startIndex < 0 || endIndex <= startIndex) continue;
        var sdkRootPath = line[(startIndex + 1)..endIndex];
        var sdkPath = FullPath.FromPath(sdkRootPath) / sdkVersion;
        if (Directory.Exists(sdkPath)) return sdkPath;
    }

    throw new InvalidOperationException($"Cannot find .NET SDK path for version '{sdkVersion}'");
}

static async Task<string> RunProcess(string fileName, string arguments)
{
    var psi = new ProcessStartInfo(fileName, arguments)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    using var process = Process.Start(psi) ??
                        throw new InvalidOperationException($"Cannot start '{fileName} {arguments}'");
    var stdoutTask = process.StandardOutput.ReadToEndAsync();
    var stderrTask = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync().ConfigureAwait(false);
    var stdout = await stdoutTask.ConfigureAwait(false);
    var stderr = await stderrTask.ConfigureAwait(false);
    if (process.ExitCode != 0)
        throw new InvalidOperationException(
            $"'{fileName} {arguments}' failed (exit {process.ExitCode}):{Environment.NewLine}{stderr}");
    return stdout;
}

static Assembly[] LoadAssembliesFromDisk(string[] assemblyPaths, string[] probeFolders)
{
    var context = new AssemblyLoadContext(null);
    context.Resolving += (_, assemblyName) =>
    {
        if (string.IsNullOrEmpty(assemblyName.Name)) return null;
        var assemblyPath = probeFolders
            .Select(folder => Path.Combine(folder, assemblyName.Name + ".dll"))
            .FirstOrDefault(File.Exists);
        if (assemblyPath is null)
            return AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a =>
                    string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
        try
        {
            return context.LoadFromAssemblyPath(assemblyPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load {assemblyPath}\n{ex}");
            return null;
        }
    };

    var result = new List<Assembly>();
    foreach (var path in assemblyPaths)
        try
        {
            result.Add(context.LoadFromAssemblyPath(path));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load {path}\n{ex}");
        }

    return [.. result];
}

async Task GenerateEditorConfigForAnalyzers()
{
    var packages = await GetAllReferencedNuGetPackages().ConfigureAwait(false);
    var globalLevelsByPackageId = GetAnalyzerConfigGlobalLevels(packages.Select(static p => p.Id));
    await Parallel.ForEachAsync(packages, async (item, cancellationToken) =>
    {
        var (packageId, packageVersion) = item;

        Console.WriteLine(packageId + "@" + packageVersion);
        var configurationFilePath = GetAnalyzerConfigurationFilePath(packageId);

        var rules = new HashSet<AnalyzerRule>();
        foreach (var assembly in await GetAnalyzerReferences(packageId, packageVersion).ConfigureAwait(false))
        foreach (var type in GetLoadableTypes(assembly))
        {
            if (type.IsAbstract || type.IsInterface)
                continue;

            if (!typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
                continue;

            if (Activator.CreateInstance(type) is not DiagnosticAnalyzer analyzer)
                continue;

            foreach (var diagnostic in analyzer.SupportedDiagnostics)
                rules.Add(new AnalyzerRule(diagnostic.Id,
                    diagnostic.Title.ToString(CultureInfo.InvariantCulture).Trim(), diagnostic.HelpLinkUri,
                    diagnostic.IsEnabledByDefault, diagnostic.DefaultSeverity,
                    diagnostic.IsEnabledByDefault ? diagnostic.DefaultSeverity : null));
        }

        if (rules.Count > 0)
        {
            // A package that ships its rules' states owns them: each rule takes its state and its "# Fix:" or
            // "# Off:" line from the package, and the SDK's file keeps none of its own. A rule the package
            // deletes drops out of the file, because only the rules its analyzers report are written.
            var packageStates = await GetPackageRuleStates(packageId, packageVersion).ConfigureAwait(false);
            if (packageStates is not null)
            {
                var reportedRuleIds = rules.Select(static rule => rule.Id).ToArray();
                foreach (var ruleId in packageStates.Undecided(reportedRuleIds))
                    Console.WriteLine($"{packageId}@{packageVersion}: {PackageRuleStates.PathInPackage} does not decide {ruleId}; written as off.");
                foreach (var ruleId in packageStates.NotReported(reportedRuleIds))
                    Console.WriteLine($"{packageId}@{packageVersion}: {PackageRuleStates.PathInPackage} decides {ruleId}, which none of its analyzers reports; left out.");
            }

            var sb = new StringBuilder();
            sb.AppendLine("# global_level controls precedence across multiple global AnalyzerConfig files.");
            sb.AppendLine("# Keep distinct values to avoid equal-level conflicts (which are ignored).");
            // Above is_global, where GetConfiguration drops comments, so the next run does not keep a second copy.
            if (packageStates is not null)
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"# Each rule's state and its Fix or Off line come from {packageId} {packageVersion}, file {PackageRuleStates.PathInPackage}.");
            sb.AppendLine("is_global = true");
            sb.AppendLine(CultureInfo.InvariantCulture, $"global_level = {globalLevelsByPackageId[packageId]}");

            var currentConfiguration = GetConfiguration(configurationFilePath);

            if (currentConfiguration.Unknowns.Length > 0)
                foreach (var unknown in currentConfiguration.Unknowns)
                    sb.AppendLine(unknown);
            else
                sb.AppendLine();

            foreach (var rule in rules.OrderBy(static rule => rule.Id, StringComparer.Ordinal))
            {
                string severity;
                string[] comments;
                if (packageStates is not null)
                {
                    var state = packageStates.StateOf(rule.Id);
                    severity = state.Severity;
                    comments = [state.Comment];
                }
                else
                {
                    var currentRuleConfiguration = currentConfiguration.Rules.FirstOrDefault(r => r.Id == rule.Id);
                    // Curated packages: a new rule stays off until someone decides it. Other packages
                    // keep the severity their authors chose.
                    var isCurated = curatedAnalyzerPackages.Contains(packageId);
                    severity = GetSeverity(currentRuleConfiguration is not null
                        ? currentRuleConfiguration.Severity
                        : isCurated ? null : rule.DefaultEffectiveSeverity);
                    comments = currentRuleConfiguration is { Comments.Length: > 0 } ? currentRuleConfiguration.Comments
                        : isCurated && currentRuleConfiguration is null ? [UncuratedRuleComment]
                        : [];
                }

                sb.AppendLine(CultureInfo.InvariantCulture, $"# {rule.Id}: {rule.Title}");
                var helpLink = NormalizeHelpLink(rule.Url, rule.Id);
                if (!string.IsNullOrEmpty(helpLink)) sb.AppendLine(CultureInfo.InvariantCulture, $"# Help link: {helpLink}");

                sb.AppendLine(CultureInfo.InvariantCulture, $"# Enabled: {rule.Enabled}, Severity: {GetSeverity(rule.DefaultSeverity)}");

                foreach (var comment in comments)
                    sb.AppendLine(comment);

                sb.AppendLine(CultureInfo.InvariantCulture, $"dotnet_diagnostic.{rule.Id}.severity = {severity}");
                sb.AppendLine();
            }

            var text = NormalizeGeneratedText(sb);
            if (File.Exists(configurationFilePath))
                if (File.ReadAllText(configurationFilePath).ReplaceLineEndings("\n") == text)
                    return;

            configurationFilePath.CreateParentDirectory();
            await File.WriteAllTextAsync(configurationFilePath, text, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref writtenFiles);

            static string GetSeverity(DiagnosticSeverity? severity)
            {
                return severity switch
                {
                    null => "none",
                    DiagnosticSeverity.Hidden => "silent",
                    DiagnosticSeverity.Info => "suggestion",
                    DiagnosticSeverity.Warning => "warning",
                    DiagnosticSeverity.Error => "error",
                    _ => throw new InvalidOperationException($"Severity '{severity}' is not supported")
                };
            }
        }
    }).ConfigureAwait(false);
}

async Task GenerateBanSymbolsForNewtonsoftJson()
{
    var bannedSymbolsFilePath = rootFolder / "src" / "Config" / "BannedSymbols.NewtonsoftJson.txt";
    var bannedSymbols = new HashSet<string>(StringComparer.Ordinal);

    var package = await DownloadNuGetPackage("Newtonsoft.Json", null, NullLogger.Instance, CancellationToken.None)
        .ConfigureAwait(false);
    var packageReader = package.PackageReader
                        ?? throw new InvalidOperationException("Downloaded package 'Newtonsoft.Json' has no reader.");
    var libItems = await packageReader.GetLibItemsAsync(CancellationToken.None).ConfigureAwait(false);

    var compatibleFrameworks = libItems.Where(item =>
        DefaultCompatibilityProvider.Instance.IsCompatible(NuGetFramework.Parse("net11.0"), item.TargetFramework));
    var items = compatibleFrameworks.SelectMany(static item => item.Items).ToArray();
    foreach (var item in items)
    {
        if (!string.Equals(Path.GetExtension(item), ".dll", StringComparison.OrdinalIgnoreCase))
            continue;

        await using var stream = packageReader.GetStream(item);
        var metadataRef = MetadataReference.CreateFromStream(stream);
        var allRefs = Net110.References.All.Add(metadataRef);

        var compilation = CSharpCompilation.Create("temp", [], allRefs);
        var jsonConvertType = compilation.GetTypeByMetadataName("Newtonsoft.Json.JsonConvert");
        if (jsonConvertType is null)
        {
            Console.WriteLine($"Warning: Could not find Newtonsoft.Json.JsonConvert in {item}");
            continue;
        }

        foreach (var type in GetAllNamespaces(jsonConvertType.ContainingAssembly))
        {
            var ns = DocumentationCommentId.CreateDeclarationId(type);
            if (ns is not null && ns.StartsWith("N:Newtonsoft", StringComparison.Ordinal)) bannedSymbols.Add(ns);
        }
    }

    var sb = new StringBuilder();
    sb.AppendLine("# Banned symbols from Newtonsoft.Json");
    foreach (var symbol in bannedSymbols.OrderBy(static s => s, StringComparer.Ordinal)) sb.AppendLine(symbol);

    var text = NormalizeGeneratedText(sb);
    if (File.Exists(bannedSymbolsFilePath))
        if (File.ReadAllText(bannedSymbolsFilePath).ReplaceLineEndings("\n") == text)
            return;

    bannedSymbolsFilePath.CreateParentDirectory();
    await File.WriteAllTextAsync(bannedSymbolsFilePath, text).ConfigureAwait(false);
    Interlocked.Increment(ref writtenFiles);
}

async Task GenerateDefaultBannedSymbols()
{
    var bannedSymbolsFilePath = rootFolder / "src" / "Config" / "BannedSymbols.txt";
    var text = DefaultBannedSymbols.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
    if (File.Exists(bannedSymbolsFilePath) &&
        File.ReadAllText(bannedSymbolsFilePath).ReplaceLineEndings("\n") == text)
    {
        return;
    }

    bannedSymbolsFilePath.CreateParentDirectory();
    await File.WriteAllTextAsync(bannedSymbolsFilePath, text).ConfigureAwait(false);
    Interlocked.Increment(ref writtenFiles);
}

FullPath GetAnalyzerConfigurationFilePath(string packageId)
{
    return rootFolder / "src" / "Config" / ("Analyzer." + packageId + ".editorconfig");
}

static string NormalizeGeneratedText(StringBuilder sb)
{
    return sb.ToString().ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
}

static string? NormalizeHelpLink(string? helpLinkUri, string ruleId)
{
    // Some analyzers (e.g. ANcpLua.Analyzers AL1602) return the rules-index URL
    // without the rule slug. Append the rule ID so the generated link points at
    // the rule-specific page rather than the index.
    if (string.IsNullOrEmpty(helpLinkUri))
        return helpLinkUri;

    return helpLinkUri.EndsWith("/rules/", StringComparison.Ordinal)
        ? helpLinkUri + ruleId
        : helpLinkUri;
}

static IReadOnlyDictionary<string, int> GetAnalyzerConfigGlobalLevels(IEnumerable<string> packageIds)
{
    var orderedIds = packageIds
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    // Stable, deterministic, collision-free within the referenced package set.
    // Low range is reserved for known "core" analyzer packs. NuGet IDs are
    // case-insensitive, so the reserved-ID matches must be case-insensitive too.
    var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var assigned = new HashSet<int>();

    foreach (var id in orderedIds)
    {
        var reserved = id switch
        {
            _ when string.Equals(id, "Microsoft.CodeAnalysis.Analyzers", StringComparison.OrdinalIgnoreCase) => 10,
            _ when string.Equals(id, "Microsoft.CodeAnalysis.NetAnalyzers", StringComparison.OrdinalIgnoreCase) => 11,
            _ when string.Equals(id, "Microsoft.CodeAnalysis.BannedApiAnalyzers", StringComparison.OrdinalIgnoreCase) => 12,
            _ when string.Equals(id, "ANcpLua.Analyzers", StringComparison.OrdinalIgnoreCase) => 13,
            _ when string.Equals(id, "AwesomeAssertions.Analyzers", StringComparison.OrdinalIgnoreCase) => 14,
            // xunit.analyzers ships as a transitive of xunit.v3 (resolved via Version.props
            // property expansion). Reserved so its config doesn't churn when the package set shifts.
            _ when string.Equals(id, "xunit.analyzers", StringComparison.OrdinalIgnoreCase) => 15,
            _ => -1
        };

        if (reserved >= 0)
        {
            result[id] = reserved;
            assigned.Add(reserved);
            continue;
        }

        // Derive a stable level from the package ID itself (FNV-1a over the
        // upper-cased UTF-8 bytes is process-deterministic, unlike the runtime's
        // randomized GetHashCode). Linear-probe on collision so adding or
        // removing unrelated packages doesn't renumber neighbors.
        var level = (int)(StableFnv1a(id) % 9000UL) + 1000;
        while (assigned.Contains(level))
            level = level == 9999 ? 1000 : level + 1;

        result[id] = level;
        assigned.Add(level);
    }

    return result;

    static ulong StableFnv1a(string value)
    {
        const ulong FnvOffsetBasis = 14695981039346656037UL;
        const ulong FnvPrime = 1099511628211UL;
        var bytes = Encoding.UTF8.GetBytes(value.ToUpperInvariant());
        var hash = FnvOffsetBasis;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= FnvPrime;
        }
        return hash;
    }
}

static IReadOnlyDictionary<string, string> LoadMsBuildProperties(FullPath rootFolder)
{
    var versionPropsPath = rootFolder / "src" / "Build" / "Common" / "Version.props";
    if (!File.Exists(versionPropsPath))
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    var doc = XDocument.Load(versionPropsPath);
    var root = doc.Root;
    if (root is null)
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // Honor the only Condition pattern used in Version.props: the standard
    // "default if undefined" guard, e.g. Condition="'$(NetAnalyzersVersion)' == ''".
    // For that pattern, only assign when the property is not already set
    // (mirrors MSBuild's evaluation of a self-referential empty check).
    // Unconditional assignments behave normally (last write wins).
    // Anything else with a Condition is skipped to avoid silently mishandling
    // a guard the loader doesn't understand.
    var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var propertyGroup in root.Elements("PropertyGroup"))
    foreach (var element in propertyGroup.Elements())
    {
        var value = element.Value.Trim();
        if (string.IsNullOrEmpty(value))
            continue;

        var name = element.Name.LocalName;
        var condition = element.Attribute("Condition")?.Value;
        if (string.IsNullOrWhiteSpace(condition))
        {
            properties[name] = value;
            continue;
        }

        var selfDefaultGuard = $"'$({name})' == ''";
        if (string.Equals(NormalizeCondition(condition), selfDefaultGuard, StringComparison.Ordinal))
            properties.TryAdd(name, value);

        // Unknown Condition shape: don't assume it's true.
    }

    return properties;

    static string NormalizeCondition(string condition) =>
        Regex.Replace(condition, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
}

async Task<(string Id, NuGetVersion Version)[]> GetAllReferencedNuGetPackages()
{
    var foundPackages = new HashSet<SourcePackageDependencyInfo>();
    var visitedPackages = new HashSet<PackageIdentity>(PackageIdentityComparer.Default);

    using var cache = new SourceCacheContext();
    var repository = Repository.Factory.GetCoreV3("https://api.nuget.org/v3/index.json");
    var resource = await repository.GetResourceAsync<PackageMetadataResource>().ConfigureAwait(false)
                   ?? throw new InvalidOperationException("nuget.org does not expose a PackageMetadataResource.");

    foreach (var package in GetReferencedNuGetPackages())
    {
        var version = package.Version is null ? null : NuGetVersion.Parse(package.Version);
        if (version is null)
        {
            var metadata = await resource.GetMetadataAsync(package.Id, true, false, cache, NullLogger.Instance,
                CancellationToken.None).ConfigureAwait(false);
            var latestPackage = metadata.MaxBy(static m => m.Identity.Version)
                                ?? throw new InvalidOperationException($"No versions found for package '{package.Id}'");
            version = latestPackage.Identity.Version;
        }

        var packageIdentity = new PackageIdentity(package.Id, version);
        await ListAllPackageDependencies(packageIdentity, [repository], NuGetFramework.AnyFramework, cache,
            NullLogger.Instance, foundPackages, visitedPackages, CancellationToken.None).ConfigureAwait(false);
    }

    // Deduplicate by package ID. For SDK-injected analyzers, honor the version
    // pinned via Version.props so the generated configs reflect the analyzer set
    // the SDK actually injects, even if a transitive dep pulls a newer version.
    // For everything else, prefer the highest version to capture all analyzer rules.
    var pinnedVersions = injectedAnalyzerVersions.ToDictionary(
        static kvp => kvp.Key,
        static kvp => NuGetVersion.Parse(kvp.Value),
        StringComparer.OrdinalIgnoreCase);

    // ListAllPackageDependencies silently `continue`s when ResolvePackage returns
    // null (e.g. the pinned version doesn't exist on the feed), so a missing
    // pinned analyzer would otherwise silently drop out of the generated set.
    // Fail loudly instead.
    var foundIds = foundPackages
        .Select(static p => p.Id)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var pinnedId in pinnedVersions.Keys)
        if (!foundIds.Contains(pinnedId))
            throw new InvalidOperationException(
                $"Pinned analyzer package '{pinnedId}@{pinnedVersions[pinnedId]}' could not be resolved on nuget.org.");

    var deduplicatedPackages = foundPackages
        .GroupBy(static p => p.Id, StringComparer.OrdinalIgnoreCase)
        .Select(g =>
        {
            if (pinnedVersions.TryGetValue(g.Key, out var pinnedVersion))
                return g.FirstOrDefault(p => p.Version == pinnedVersion)
                    ?? throw new InvalidOperationException(
                        $"Pinned analyzer package '{g.Key}' version '{pinnedVersion}' was not resolved.");

            return g.OrderByDescending(static p => p.Version).First();
        })
        .Select(static p => (p.Id, p.Version))
        .ToArray();

    return deduplicatedPackages;

    static async Task ListAllPackageDependencies(
        PackageIdentity package,
        IEnumerable<SourceRepository> repositories,
        NuGetFramework framework,
        SourceCacheContext cache,
        ILogger logger,
        ISet<SourcePackageDependencyInfo> dependencies,
        ISet<PackageIdentity> visited,
        CancellationToken cancellationToken)
    {
        // Track visited identities in a typed PackageIdentity set so the
        // early-exit check is an O(1) hash lookup (using NuGet's canonical
        // PackageIdentityComparer) rather than the O(n) LINQ Contains that
        // covariance silently produced when querying a HashSet typed for
        // SourcePackageDependencyInfo with a base PackageIdentity argument.
        if (!visited.Add(package)) return;

        var sourceRepositories = repositories as IReadOnlyList<SourceRepository> ?? repositories.ToList();

        foreach (var repository in sourceRepositories)
        {
            var dependencyInfoResource =
                await repository.GetResourceAsync<DependencyInfoResource>().ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"Source '{repository.PackageSource.Source}' does not expose a DependencyInfoResource.");
            var dependencyInfo =
                await dependencyInfoResource.ResolvePackage(package, framework, cache, logger, cancellationToken)
                    .ConfigureAwait(false);

            if (dependencyInfo is null) continue;

            if (!dependencies.Add(dependencyInfo)) continue;
            foreach (var dependency in dependencyInfo.Dependencies)
                await ListAllPackageDependencies(
                    new PackageIdentity(dependency.Id, dependency.VersionRange.MinVersion),
                    sourceRepositories,
                    framework,
                    cache,
                    logger,
                    dependencies,
                    visited,
                    cancellationToken).ConfigureAwait(false);
        }
    }
}

IEnumerable<(string Id, string? Version)> GetReferencedNuGetPackages()
{
    var emittedKeys = new HashSet<(string Id, string? Version)>(VersionedPackageKeyComparer.Instance);
    var emittedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var (name, rawVersion) in ScanNuGetPackageReferences(rootFolder / "src"))
    {
        var version = rawVersion ?? centralPackageVersions.GetValueOrDefault(name);
        if (version is not null && version.Contains("$(", StringComparison.Ordinal))
        {
            version = ResolveMsBuildProperty(version, msbuildProperties);
            if (ContainsUnresolvedProperty(version))
                continue;
        }

        if (!emittedKeys.Add((name, version)))
            continue;

        emittedIds.Add(name);
        yield return (name, version);
    }

    foreach (var (packageId, version) in injectedAnalyzerVersions)
        if (emittedIds.Add(packageId))
            yield return (packageId, version);
}

static Dictionary<string, string> LoadCentralPackageVersions(FullPath directoryPackagesProps)
{
    var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (!File.Exists(directoryPackagesProps))
        return versions;

    foreach (var element in XDocument.Load(directoryPackagesProps).Descendants("PackageVersion"))
        if (element.Attribute("Include")?.Value is { Length: > 0 } id && element.Attribute("Version")?.Value is { Length: > 0 } version)
            versions[id] = version;

    return versions;
}

static IEnumerable<(string Name, string? Version)> ScanNuGetPackageReferences(FullPath sourceDirectory)
{
    string[] ignoredSegments = ["bin", "obj", ".git", ".vs"];
    var files = Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories)
        .Where(static file => Path.GetExtension(file) is ".csproj" or ".props" or ".targets");

    foreach (var file in files)
    {
        if (Path.GetRelativePath(sourceDirectory, file)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => ignoredSegments.Contains(segment, StringComparer.OrdinalIgnoreCase)))
            continue;

        foreach (var element in XDocument.Load(file).Descendants())
        {
            if (element.Name.LocalName is not ("PackageReference" or "GlobalPackageReference"))
                continue;
            if (element.Attribute("Include")?.Value is not { Length: > 0 } name)
                continue;

            yield return (name,
                element.Attribute("Version")?.Value
                ?? element.Attribute("VersionOverride")?.Value
                ?? element.Element(element.Name.Namespace + "Version")?.Value);
        }
    }
}

static bool ContainsUnresolvedProperty(string? value) =>
    value is not null && value.Contains("$(", StringComparison.Ordinal);

static string ResolveMsBuildProperty(string value, IReadOnlyDictionary<string, string> properties)
{
    // Recursively expand $(...) references with a bounded depth and cycle guard.
    const int MaxDepth = 16;
    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var current = value;
    for (var depth = 0; depth < MaxDepth; depth++)
    {
        if (string.IsNullOrEmpty(current))
            return current;

        var match = Regex.Match(current, @"^\$\(([^)]+)\)$", RegexOptions.CultureInvariant);
        if (!match.Success)
            return current;

        var propertyName = match.Groups[1].Value;
        if (!visited.Add(propertyName) || !properties.TryGetValue(propertyName, out var resolved))
            return current;

        current = resolved;
    }

    return current;
}

static FullPath GetRootFolderPath()
{
    var path = FullPath.CurrentDirectory();
    while (!path.IsEmpty)
    {
        // In a regular checkout `.git` is a directory; in a worktree it is a
        // file pointing at the real gitdir. Accept both so worktree layouts work.
        var gitMarker = path / ".git";
        if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
            return path;

        path = path.Parent;
    }

    throw new InvalidOperationException("Cannot find the root folder");
}

static async Task<Assembly[]> GetAnalyzerReferences(string packageId, NuGetVersion version)
{
    var logger = NullLogger.Instance;
    var cancellationToken = CancellationToken.None;

    var package = await DownloadNuGetPackage(packageId, version, logger, cancellationToken).ConfigureAwait(false);
    var packageReader = package.PackageReader
                        ?? throw new InvalidOperationException($"Downloaded package '{packageId}' has no reader.");
    var result = new List<Assembly>();
    var files = packageReader.GetFiles("analyzers");
    var filesGroupedByFolder = files.GroupBy(Path.GetDirectoryName).ToArray();
    foreach (var group in filesGroupedByFolder)
    {
        var context = new AssemblyLoadContext(null);
        context.Resolving += (_, assemblyName) =>
        {
            if (assemblyName.Name is null)
                return null;

            var assemblyFileName = assemblyName.Name + ".dll";

            foreach (var folder in GetProbeFolders())
            {
                var files = filesGroupedByFolder.FirstOrDefault(group =>
                    string.Equals(group.Key, folder, StringComparison.OrdinalIgnoreCase));

                var assemblyPath = files?.FirstOrDefault(f =>
                    string.Equals(Path.GetFileName(f), assemblyFileName, StringComparison.OrdinalIgnoreCase));
                if (assemblyPath != null)
                {
                    using var stream = packageReader.GetStream(assemblyPath);
                    return context.LoadFromStream(stream);
                }
            }

            return null;

            IEnumerable<string> GetProbeFolders()
            {
                var key = group.Key;
                while (!string.IsNullOrEmpty(key))
                {
                    yield return key;
                    key = Path.GetDirectoryName(key);
                }
            }
        };

        foreach (var file in group)
        {
            var extension = Path.GetExtension(file);
            if (!string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                await using var stream = packageReader.GetStream(file);
                result.Add(context.LoadFromStream(stream));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load {file}\n{ex}");
            }
        }
    }

    return [.. result];
}

// The states the package ships for its rules, or null when it ships none (docs/specs/shared-rule-set.md).
static async Task<PackageRuleStates?> GetPackageRuleStates(string packageId, NuGetVersion version)
{
    using var package = await DownloadNuGetPackage(packageId, version, NullLogger.Instance, CancellationToken.None)
        .ConfigureAwait(false);
    var packageReader = package.PackageReader
                        ?? throw new InvalidOperationException($"Downloaded package '{packageId}' has no reader.");
    var path = packageReader.GetFiles().FirstOrDefault(static file =>
        string.Equals(file.Replace('\\', '/'), PackageRuleStates.PathInPackage, StringComparison.OrdinalIgnoreCase));
    if (path is null)
        return null;

    using var reader = new StreamReader(packageReader.GetStream(path));
    var lines = new List<string>();
    while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        lines.Add(line);

    var states = PackageRuleStates.Parse($"{packageId} {version}", lines);
    if (states is null)
        Console.WriteLine($"{packageId}@{version}: {PackageRuleStates.PathInPackage} decides no rule in the two states; the SDK file's lines stay.");

    return states;
}

static (AnalyzerConfiguration[] Rules, string[] Unknowns) GetConfiguration(FullPath editorconfig)
{
    var rules = new List<AnalyzerConfiguration>();
    var unknowns = new List<string>();

    if (!File.Exists(editorconfig))
        return ([], []);

    var currentComment = new List<string>();

    var lines = File.ReadAllLines(editorconfig);

    foreach (var line in lines)
        try
        {
            if (line.StartsWith('#'))
            {
                if (line.StartsWith("# Enabled: ", StringComparison.Ordinal))
                    continue;

                if (line.StartsWith("# Default severity: ", StringComparison.Ordinal))
                    continue;

                if (line.StartsWith("# Help link: ", StringComparison.Ordinal))
                    continue;

                currentComment.Add(line);
                continue;
            }

            if (line.StartsWith("is_global", StringComparison.Ordinal))
                continue;

            if (line.StartsWith("global_level", StringComparison.Ordinal))
                continue;

            var match = Patterns.DiagnosticSeverity.Match(line);
            if (match.Success)
            {
                DiagnosticSeverity? diagnosticSeverity = null;
                var severityValue = match.Groups["Severity"].Value;
                switch (severityValue)
                {
                    case "silent":
                        diagnosticSeverity = DiagnosticSeverity.Hidden;
                        break;
                    case "suggestion":
                        diagnosticSeverity = DiagnosticSeverity.Info;
                        break;
                    default:
                    {
                        if (Enum.TryParse<DiagnosticSeverity>(severityValue, true, out var severity))
                            diagnosticSeverity = severity;
                        break;
                    }
                }

                rules.Add(new AnalyzerConfiguration(match.Groups["RuleId"].Value, [.. currentComment.Skip(1)],
                    diagnosticSeverity));
            }
            else
            {
                unknowns.AddRange(currentComment);

                if (rules.Count is 0 || !string.IsNullOrEmpty(line)) unknowns.Add(line);
            }
        }
        finally
        {
            if (!line.StartsWith('#')) currentComment.Clear();
        }

    return (rules.ToArray(), unknowns.ToArray());
}

static async Task<DownloadResourceResult> DownloadNuGetPackage(string packageId, NuGetVersion? version, ILogger logger,
    CancellationToken cancellationToken)
{
    var settings = Settings.LoadDefaultSettings(null);
    var globalPackagesFolder = SettingsUtility.GetGlobalPackagesFolder(settings);
    const string Source = "https://api.nuget.org/v3/index.json";

    using var cache = new SourceCacheContext();
    var repository = Repository.Factory.GetCoreV3(Source);
    var resource = await repository.GetResourceAsync<FindPackageByIdResource>().ConfigureAwait(false)
                   ?? throw new InvalidOperationException($"Source '{Source}' does not expose a FindPackageByIdResource.");

    if (version is null)
    {
        var metadataResource = await repository.GetResourceAsync<PackageMetadataResource>().ConfigureAwait(false)
                               ?? throw new InvalidOperationException(
                                   $"Source '{Source}' does not expose a PackageMetadataResource.");
        var metadata = await metadataResource.GetMetadataAsync(packageId, true, false, cache, NullLogger.Instance,
            CancellationToken.None).ConfigureAwait(false);
        var latestPackage = metadata.MaxBy(static m => m.Identity.Version)
                            ?? throw new InvalidOperationException($"No versions found for package '{packageId}'");
        version = latestPackage.Identity.Version;
    }

    var package = GlobalPackagesFolderUtility.GetPackage(new PackageIdentity(packageId, version), globalPackagesFolder);
    if (package is null || package.Status is DownloadResourceResultStatus.NotFound)
    {
        using var packageStream = new MemoryStream();
        await resource.CopyNupkgToStreamAsync(
            packageId,
            version,
            packageStream,
            cache,
            logger,
            cancellationToken).ConfigureAwait(false);

        packageStream.Seek(0, SeekOrigin.Begin);

        package = await GlobalPackagesFolderUtility.AddPackageAsync(
            Source,
            new PackageIdentity(packageId, version),
            packageStream,
            globalPackagesFolder,
            Guid.Empty,
            ClientPolicyContext.GetClientPolicy(settings, logger),
            logger,
            cancellationToken).ConfigureAwait(false);
    }

    return package;
}

static IEnumerable<INamespaceSymbol> GetAllNamespaces(IAssemblySymbol assembly)
{
    var result = new List<INamespaceSymbol>();
    foreach (var module in assembly.Modules) ProcessNamespace(result, module.GlobalNamespace);

    return result;

    static void ProcessNamespace(ICollection<INamespaceSymbol> result, INamespaceSymbol ns)
    {
        result.Add(ns);
        foreach (var nestedNs in ns.GetNamespaceMembers()) ProcessNamespace(result, nestedNs);
    }
}

static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
{
    try
    {
        return assembly.GetTypes();
    }
    catch (ReflectionTypeLoadException ex)
    {
        return ex.Types.OfType<Type>();
    }
}

file sealed record AnalyzerRule(
    string Id,
    string Title,
    string? Url,
    bool Enabled,
    DiagnosticSeverity DefaultSeverity,
    DiagnosticSeverity? DefaultEffectiveSeverity);

file sealed record AnalyzerConfiguration(string Id, string[] Comments, DiagnosticSeverity? Severity);

// Equality comparer for (id, version) where id is case-insensitive and
// version is compared ordinally. Used to dedupe top-level package yields
// without collapsing distinct versions of the same id.
file sealed class VersionedPackageKeyComparer : IEqualityComparer<(string Id, string? Version)>
{
    public static readonly VersionedPackageKeyComparer Instance = new();

    public bool Equals((string Id, string? Version) x, (string Id, string? Version) y) =>
        StringComparer.OrdinalIgnoreCase.Equals(x.Id, y.Id) &&
        StringComparer.Ordinal.Equals(x.Version, y.Version);

    public int GetHashCode((string Id, string? Version) obj) =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id),
            obj.Version is null ? 0 : StringComparer.Ordinal.GetHashCode(obj.Version));
}

internal static partial class Patterns
{
    public static readonly Regex DiagnosticSeverity = MyRegex();

    [GeneratedRegex(@"^dotnet_diagnostic\.(?<RuleId>[a-zA-Z0-9_]+).severity\s*=\s*(?<Severity>[a-z]+)",
        RegexOptions.Compiled)]
    private static partial Regex MyRegex();
}
