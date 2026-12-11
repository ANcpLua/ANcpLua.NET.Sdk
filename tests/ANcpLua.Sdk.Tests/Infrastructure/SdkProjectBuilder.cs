using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Meziantou.Framework;
using Xunit;

namespace ANcpLua.Sdk.Tests.Infrastructure;

/// <summary>
///     A throwaway consumer of the packed SDK, shaped the way a repository uses ANcpLua.NET.Sdk 6: a project on
///     Microsoft.NET.Sdk (or another project SDK), one <c>&lt;Sdk Name="ANcpLua.NET.Sdk" /&gt;</c> in the root
///     Directory.Build.props, and the SDK's version in global.json under msbuild-sdks.
/// </summary>
public sealed class SdkProjectBuilder : IAsyncDisposable
{
    private const string DefaultProjectFilename = "ANcpLua.TestProject.csproj";

    // The JavaScript project SDK nami's nami.mcp.esproj uses (its global.json, 2026-12-11).
    private const string JavaScriptSdkName = "Microsoft.VisualStudio.JavaScript.Sdk";
    private const string JavaScriptSdkVersion = "1.0.7204101";

    private readonly PackageFixture _fixture;
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();
    private readonly FullPath _githubStepSummaryFile;
    private readonly List<NuGetReference> _packages = [];
    private readonly List<(string Name, string Content)> _sourceFiles = [];
    private readonly List<XElement> _additionalProjectElements = [];
    private readonly Dictionary<string, string> _properties = new(StringComparer.Ordinal);
    private readonly HashSet<string> _propertiesToRecord = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _msbuildSdks = new(StringComparer.Ordinal);

    private string _projectSdk = ProjectSdk.Default;
    private string _projectFilename = DefaultProjectFilename;
    private string _directoryBuildPropsContent = string.Empty;
    private bool _withSdkElement = true;
    private string? _targetFramework;
    private string? _outputType;
    private int _buildCount;

    private SdkProjectBuilder(PackageFixture fixture)
    {
        _fixture = fixture;
        _githubStepSummaryFile = _directory.CreateEmptyFile("GITHUB_STEP_SUMMARY.txt");
        _msbuildSdks[PackageFixture.SdkName] = fixture.Version;

        _directory.CreateTextFile("NuGet.config", $"""
            <configuration>
                <config>
                    <add key="globalPackagesFolder" value="{_fixture.PackageDirectory}/packages" />
                </config>
                <packageSources>
                    <clear />
                    <add key="TestSource" value="{_fixture.PackageDirectory}" />
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                </packageSources>
            </configuration>
            """);
    }

    public FullPath RootFolder => _directory.FullPath;

    public string ProjectFilename => _projectFilename;

    public IEnumerable<(string Name, string Value)> GitHubEnvironmentVariables
    {
        get
        {
            yield return ("GITHUB_ACTIONS", "true");
            yield return ("GITHUB_STEP_SUMMARY", _githubStepSummaryFile);
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The factory returns the builder unowned; every call site wraps the result in `await using`.")]
    public static SdkProjectBuilder Create(PackageFixture fixture) =>
        new SdkProjectBuilder(fixture).WithTargetFramework(Tfm.Net110);

    public SdkProjectBuilder WithProjectSdk(string projectSdk)
    {
        _projectSdk = projectSdk;
        return this;
    }

    public SdkProjectBuilder WithTargetFramework(string tfm)
    {
        _targetFramework = tfm;
        return this;
    }

    public SdkProjectBuilder WithOutputType(string type)
    {
        _outputType = type;
        return this;
    }

    public SdkProjectBuilder WithProperty(string name, string value)
    {
        switch (name)
        {
            case Prop.TargetFramework:
                _targetFramework = value;
                break;
            case Prop.OutputType:
                _outputType = value;
                break;
            default:
                _properties[name] = value;
                break;
        }

        return this;
    }

    public SdkProjectBuilder WithPackage(string name, string version)
    {
        _packages.Add(new NuGetReference(name, version));
        return this;
    }

    public SdkProjectBuilder WithFilename(string filename)
    {
        _projectFilename = filename;
        return this;
    }

    public SdkProjectBuilder WithAdditionalProjectElement(XElement element)
    {
        _additionalProjectElements.Add(element);
        return this;
    }

    /// <summary>Content of the root Directory.Build.props after the Sdk element.</summary>
    public SdkProjectBuilder WithDirectoryBuildPropsContent(string content)
    {
        _directoryBuildPropsContent = content;
        return this;
    }

    /// <summary>Leaves the Sdk element out of Directory.Build.props, for a baseline of the same projects without the SDK.</summary>
    public SdkProjectBuilder WithoutSdkElement()
    {
        _withSdkElement = false;
        return this;
    }

    public SdkProjectBuilder RecordProperties(params string[] propertyNames)
    {
        foreach (var name in propertyNames)
            _propertiesToRecord.Add(name);

        return this;
    }

    public SdkProjectBuilder AddSource(string filename, string content)
    {
        _sourceFiles.Add((filename, content));
        return this;
    }

    /// <summary>
    ///     Writes a file unless it already has this content, so a second build of the same tree is an incremental
    ///     build: a file written again is newer than the outputs and makes MSBuild compile again.
    /// </summary>
    public FullPath AddFile(string relativePath, string content)
    {
        var path = _directory.FullPath / relativePath;
        path.CreateParentDirectory();
        if (!File.Exists(path) || File.ReadAllText(path) != content)
            File.WriteAllText(path, content);
        return path;
    }

    /// <summary>
    ///     A JavaScript project under the same Directory.Build.props, as nami's nami.mcp.esproj is. It runs no
    ///     package manager, so restore and evaluation need nothing but the SDK from nuget.org.
    /// </summary>
    public FullPath AddJavaScriptProject(string relativePath)
    {
        _msbuildSdks[JavaScriptSdkName] = JavaScriptSdkVersion;
        return AddFile(relativePath, $"""
            <Project Sdk="{JavaScriptSdkName}">
              <PropertyGroup>
                <ShouldRunNpmInstall>false</ShouldRunNpmInstall>
                <ShouldRunBuildScript>false</ShouldRunBuildScript>
              </PropertyGroup>
            </Project>
            """);
    }

    public Task<BuildResult> BuildAsync(
        string[]? buildArguments = null,
        (string Name, string Value)[]? environmentVariables = null)
    {
        Materialize();
        return ExecuteDotnetCommandAsync("build", buildArguments, environmentVariables);
    }

    /// <summary>Runs dotnet with the given arguments in the project folder, without a binary log.</summary>
    public Task<(int ExitCode, string Output)> RunDotnetAsync(params string[] arguments) =>
        RunDotnetAsync(environmentVariables: [], arguments);

    /// <summary>Runs dotnet with the given arguments and environment variables in the project folder, without a binary log.</summary>
    public async Task<(int ExitCode, string Output)> RunDotnetAsync(
        (string Name, string Value)[] environmentVariables,
        params string[] arguments)
    {
        Materialize();
        var (exitCode, output) = await RunWithRetriesAsync([.. arguments], environmentVariables);
        Output?.WriteLine("Process exit code: " + exitCode);
        Output?.WriteLine(XmlSanitizer.Sanitize(output));
        return (exitCode, output);
    }

    private void Materialize()
    {
        var sdks = string.Join(",\n", _msbuildSdks.Select(static sdk => $"    \"{sdk.Key}\": \"{sdk.Value}\""));
        AddFile("global.json", $$"""
            {
              "sdk": {
                "rollForward": "latestMinor",
                "version": "11.0.101"
              },
              "msbuild-sdks": {
            {{sdks}}
              }
            }
            """);

        var sdkElement = _withSdkElement ? $"""<Sdk Name="{PackageFixture.SdkName}" />""" : string.Empty;
        AddFile("Directory.Build.props", $"""
            <Project>
                {sdkElement}
                {_directoryBuildPropsContent}
            </Project>
            """);

        GenerateCsprojFile();
        foreach (var (name, content) in _sourceFiles)
            AddFile(name, content);
    }

    private void GenerateCsprojFile()
    {
        var properties = new XElement("PropertyGroup",
            new XElement("ErrorLog", "BuildOutput.$(TargetFramework).sarif,version=2.1"),
            new XElement("OutputType", _outputType ?? "exe"));

        if (_targetFramework is not null)
            properties.Add(new XElement("TargetFramework", _targetFramework));
        foreach (var (key, value) in _properties)
            properties.Add(new XElement(key, value));

        var packages = new XElement("ItemGroup");
        foreach (var package in _packages)
            packages.Add(new XElement("PackageReference",
                new XAttribute("Include", package.Name),
                new XAttribute("Version", package.Version)));

        AddFile(_projectFilename, $"""
            <Project Sdk="{_projectSdk}">
                {properties}
                {packages}
                {string.Join('\n', _additionalProjectElements.Select(static e => e.ToString()))}
            {GetRecordPropertiesTargetXml()}
            </Project>
            """);
    }

    public async ValueTask DisposeAsync()
    {
        if (File.Exists(_githubStepSummaryFile))
            TestContext.Current.AddAttachment(
                "GITHUB_STEP_SUMMARY",
                XmlSanitizer.Sanitize(await File.ReadAllTextAsync(_githubStepSummaryFile)));

        await _directory.DisposeAsync();
    }

    private static ITestOutputHelper? Output => TestContext.Current.TestOutputHelper;

    private async Task<BuildResult> ExecuteDotnetCommandAsync(
        string command,
        string[]? arguments,
        (string Name, string Value)[]? environmentVariables)
    {
        _buildCount++;
        LogProjectFiles(command);

        var processArguments = new List<string> { command };
        if (arguments is not null)
            processArguments.AddRange(arguments);
        processArguments.Add("/bl");

        var (exitCode, output) = await RunWithRetriesAsync(processArguments, environmentVariables);

        Output?.WriteLine("Process exit code: " + exitCode);
        Output?.WriteLine(XmlSanitizer.Sanitize(output));

        var sarif = LoadSarif();
        if (sarif is not null)
            Output?.WriteLine("Sarif result:\n" +
                              XmlSanitizer.Sanitize(string.Join("\n", sarif.AllResults().Select(static r => r.ToString()))));

        if (output.Contains("Could not resolve SDK", StringComparison.Ordinal))
            Assert.Fail("The SDK cannot be found, expected version: " + _fixture.Version);

        var binlog = await File.ReadAllBytesAsync(_directory.FullPath / "msbuild.binlog");
        TestContext.Current.AddAttachment($"msbuild{_buildCount}.binlog", binlog);

        return new BuildResult(exitCode, output, sarif, binlog)
        {
            RecordedProperties = LoadRecordedProperties(_directory.FullPath)
        };
    }

    private async Task<(int ExitCode, string Output)> RunWithRetriesAsync(
        List<string> processArguments,
        (string Name, string Value)[]? environmentVariables)
    {
        var dotnetPath = await DotNetSdk.GetAsync(NetSdkVersion.Net110);
        var dotnetRoot = Path.GetDirectoryName(dotnetPath.Value)
                         ?? throw new InvalidOperationException("Cannot resolve dotnet root.");
        var configureEnvironment = BuildEnvironmentConfigurator(dotnetPath, dotnetRoot, environmentVariables);

        Output?.WriteLine("Executing: " + dotnetPath + " " + string.Join(' ', processArguments));

        async Task<(int ExitCode, string Output)> RunAsync()
        {
            var result = await ProcessWrapper.Create(dotnetPath)
                .WithWorkingDirectory(_directory.FullPath)
                .WithArguments(processArguments)
                .WithEnvironmentVariables(configureEnvironment)
                .WithValidation(ProcessValidationMode.None)
                .ExecuteBufferedAsync(TestContext.Current.CancellationToken);
            return (result.ExitCode.Value, result.Output.ToString());
        }

        var (exitCode, output) = await RunAsync();
        const int MaxRetries = 5;
        for (var retry = 0; retry < MaxRetries && exitCode is not 0 && IsTransientSdkError(output); retry++)
        {
            Output?.WriteLine($"SDK resolution or restore error detected, retrying ({retry + 1}/{MaxRetries})...");
            await Task.Delay(100 * (1 << retry));
            (exitCode, output) = await RunAsync();
        }

        return (exitCode, output);
    }

    private Action<ProcessWrapperEnvironmentVariables> BuildEnvironmentConfigurator(
        FullPath dotnetPath,
        string dotnetRoot,
        (string Name, string Value)[]? callerEnvironment)
    {
        var packageDirectory = _fixture.PackageDirectory;
        var architectureRootKey = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "DOTNET_ROOT_X64",
            Architecture.Arm64 => "DOTNET_ROOT_ARM64",
            _ => null
        };
        var msbuildSdksPath = ResolveMsBuildSdksPath(dotnetRoot);
        var blankedKeys = Environment.GetEnvironmentVariables().Keys.OfType<string>().Where(IsInheritedCiKey).ToArray();

        return variables =>
        {
            // Blank (override to empty), not Remove: ProcessWrapper's Remove only drops overrides,
            // so an inherited CI/GITHUB_ACTIONS would still flow to the child and flip it into CI mode.
            foreach (var key in CiVariables)
                variables.Set(key, "");
            variables.Set("DOTNET_ENVIRONMENT", "");
            foreach (var key in blankedKeys)
                variables.Set(key, "");

            variables.Set("MSBUILDLOGALLENVIRONMENTVARIABLES", "true");
            // SDK 11 builds through the MSBuild server by default. Each throwaway project would start
            // its own, and a server that misses its connect window falls back mid-build, which left
            // binlog item lists empty on CI. Build in-process instead.
            variables.Set("DOTNET_CLI_USE_MSBUILD_SERVER", "0");
            variables.Set("DOTNET_ROOT", dotnetRoot);
            if (architectureRootKey is not null)
                variables.Set(architectureRootKey, dotnetRoot);
            variables.Set("DOTNET_HOST_PATH", dotnetPath);
            variables.Set("NUGET_HTTP_CACHE_PATH", packageDirectory / "http-cache");
            variables.Set("NUGET_PACKAGES", packageDirectory / "packages");
            variables.Set("NUGET_SCRATCH", packageDirectory / "nuget-scratch");
            variables.Set("NUGET_PLUGINS_CACHE_PATH", packageDirectory / "nuget-plugins-cache");
            if (msbuildSdksPath is not null)
                variables.Set("MSBuildSDKsPath", msbuildSdksPath);

            if (callerEnvironment is not null)
                foreach (var (name, value) in callerEnvironment)
                    variables.Set(name, value);
        };
    }

    /// <summary>Every variable the CI detection of Build/Common/Common.props reads; a test build starts with none of them.</summary>
    public static IReadOnlyList<string> CiVariables { get; } =
    [
        "CI", "GITHUB_ACTIONS", "TF_BUILD", "APPVEYOR", "GITLAB_CI", "TRAVIS", "CIRCLECI", "BUILDKITE", "DRONE",
        "JENKINS_URL", "BITBUCKET_BUILD_NUMBER", "CODEBUILD_BUILD_ID", "TEAMCITY_VERSION", "JB_SPACE_API_URL",
        "BUILD_ID", "BUILD_URL", "PROJECT_ID"
    ];

    private static bool IsInheritedCiKey(string key) =>
        key.StartsWith("GITHUB", StringComparison.Ordinal) ||
        key.StartsWith("RUNNER_", StringComparison.Ordinal) ||
        key.StartsWith("VSTEST", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveMsBuildSdksPath(string dotnetRoot)
    {
        var sdkRoot = Path.Combine(dotnetRoot, "sdk");
        if (!Directory.Exists(sdkRoot))
            return null;

        var preferred = Path.Combine(sdkRoot, Path.GetFileName(dotnetRoot));
        var sdkPath = Directory.Exists(preferred)
            ? preferred
            : Directory.GetDirectories(sdkRoot)
                .OrderByDescending(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

        if (sdkPath is null)
            return null;

        var path = Path.Combine(sdkPath, "Sdks");
        return Directory.Exists(path) ? path : null;
    }

    private static bool IsTransientSdkError(string output) =>
        output.Contains("error MSB4236", StringComparison.Ordinal) ||
        output.Contains("The project file may be invalid or missing targets required for restore", StringComparison.Ordinal);

    private SarifFile? LoadSarif()
    {
        var files = Directory.EnumerateFiles(_directory.FullPath, "BuildOutput*.sarif")
            .OrderBy(static f => f, StringComparer.Ordinal)
            .ToList();

        if (files.Count is 0)
        {
            Output?.WriteLine("No BuildOutput*.sarif files found in " + _directory.FullPath);
            return null;
        }

        if (files.Count is 1)
            return JsonSerializer.Deserialize<SarifFile>(File.ReadAllBytes(files[0]));

        var runs = new List<SarifFileRun>();
        foreach (var file in files)
            if (JsonSerializer.Deserialize<SarifFile>(File.ReadAllBytes(file))?.Runs is { } fileRuns)
                runs.AddRange(fileRuns);

        return new SarifFile { Runs = [.. runs] };
    }

    private void LogProjectFiles(string command)
    {
        if (Output is null)
            return;

        foreach (var file in Directory.GetFiles(_directory.FullPath, "*", SearchOption.AllDirectories))
        {
            Output.WriteLine("File: " + file);
            if (Path.GetExtension(file).Equals(".binlog", StringComparison.OrdinalIgnoreCase))
                Output.WriteLine("<binary file skipped>");
            else
                Output.WriteLine(XmlSanitizer.Sanitize(File.ReadAllText(file)));
        }

        Output.WriteLine("-------- dotnet " + command);
    }

    private string GetRecordPropertiesTargetXml()
    {
        if (_propertiesToRecord.Count is 0)
            return string.Empty;

        var items = new StringBuilder();
        foreach (var name in _propertiesToRecord.OrderBy(static n => n, StringComparer.Ordinal))
        {
            if (items.Length > 0)
                items.AppendLine();
            items.Append("      <_Recorded Include=\"").Append(name).Append("=$(").Append(name).Append(")\" />");
        }

        return $"""
                  <Target Name="_WriteRecordedProperties" AfterTargets="Build">
                    <ItemGroup>
                {items}
                    </ItemGroup>
                    <WriteLinesToFile File="$(MSBuildProjectDirectory)\obj\recorded.$(TargetFramework).properties"
                                      Lines="@(_Recorded)"
                                      Overwrite="true" />
                  </Target>
                """;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadRecordedProperties(string projectDirectory)
    {
        var objDir = Path.Combine(projectDirectory, "obj");
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        if (!Directory.Exists(objDir))
            return result;

        const string Prefix = "recorded.";
        foreach (var file in Directory.EnumerateFiles(objDir, "recorded.*.properties"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (!stem.StartsWith(Prefix, StringComparison.Ordinal))
                continue;

            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in File.ReadLines(file))
            {
                var index = line.IndexOf('=');
                if (index > 0)
                    props[line[..index]] = line[(index + 1)..];
            }

            result[stem[Prefix.Length..]] = props;
        }

        return result;
    }
}

internal static class XmlSanitizer
{
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;

        return text.All(IsValidXmlChar) ? text : new string([.. text.Where(IsValidXmlChar)]);
    }

    private static bool IsValidXmlChar(char ch) =>
        ch == 0x09 || ch == 0x0A || ch == 0x0D || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD);
}
