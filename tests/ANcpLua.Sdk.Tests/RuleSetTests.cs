using System.Text;
using System.Text.RegularExpressions;

namespace ANcpLua.Sdk.Tests;

/// <summary>
///     The shared rule set in src/Config (docs/specs/shared-rule-set.md): what its files must contain,
///     and that a project gets it with and without the rest of the SDK.
/// </summary>
public sealed partial class RuleSetTests(PackageFixture fixture) : SdkTestBase(fixture)
{
    private static readonly string s_config = RepositoryRoot.Locate()["src/Config"];

    // The set's curated files. An analyzer package the set does not curate keeps its authors' states.
    private static readonly string[] s_curatedFiles =
    [
        "Rider.editorconfig",
        "Global.editorconfig",
        "Compiler.editorconfig",
        "Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig"
    ];

    // A member that nothing uses: IDE0051 in the build, UnusedMember.Local in Rider.
    private const string UnusedPrivateMember = """
        namespace Consumer;

        /// <summary>Sample.</summary>
        public sealed class Sample
        {
            private static int Unused() => 1;
        }
        """;

    /// <summary>A1: every C# inspection that jb reports as a warning or error by default has a decision.</summary>
    [Fact]
    public void RiderFile_DecidesEveryInspectionThatWarnsByDefault()
    {
        var decided = ReadDecisions(Path.Combine(s_config, "Rider.editorconfig")).Select(static d => d.Key).ToHashSet(StringComparer.Ordinal);
        var snapshot = Path.Combine(RepositoryRoot.Locate()["tests/ANcpLua.Sdk.Tests/RuleSet"], "jb-inspections.tsv");

        var missing = new List<string>();
        foreach (var line in File.ReadLines(snapshot))
        {
            if (line.StartsWith('#') || line.Length is 0)
                continue;

            var columns = line.Split('\t');
            var (id, categories) = (columns[0], columns[2].Split(',', StringSplitOptions.RemoveEmptyEntries));
            if (!IsDecidedByTheRiderFile(id, categories))
                continue;

            if (!decided.Contains(RiderKey(id)))
                missing.Add(id);
        }

        missing.Should().BeEmpty("each inspection needs 'warning' with its fix or 'none' with its reason in Rider.editorconfig");
    }

    /// <summary>A2: a rule that is on names its text fix, a rule that is off names its reason.</summary>
    [Fact]
    public void CuratedFiles_NameAFixForEachRuleThatIsOnAndAReasonForEachThatIsOff()
    {
        var undocumented = new List<string>();
        foreach (var file in s_curatedFiles)
        foreach (var decision in ReadDecisions(Path.Combine(s_config, file)))
        {
            var marker = decision.Severity is "warning" or "error" ? "# Fix: " : "# Off: ";
            if (decision.Severity is not ("warning" or "error" or "none") ||
                !decision.Comments.Any(comment => comment.StartsWith(marker, StringComparison.Ordinal) && comment.Length > marker.Length + 10))
                undocumented.Add($"{file}: {decision.Key} = {decision.Severity}");
        }

        undocumented.Should().BeEmpty("the set has two states, on with a fix and off with a reason");
    }

    /// <summary>A3: no key is set in two global files, so no answer depends on global_level.</summary>
    [Fact]
    public void GlobalFiles_SetEachKeyOnce()
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var twice = new List<string>();
        foreach (var path in Directory.EnumerateFiles(s_config, "*.editorconfig").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            foreach (var line in File.ReadLines(path))
            {
                var match = KeyValue().Match(line);
                if (!match.Success || match.Groups["key"].Value is "is_global" or "global_level")
                    continue;

                var key = match.Groups["key"].Value;
                if (owners.TryGetValue(key, out var owner) && owner != file)
                    twice.Add($"{key}: {owner} and {file}");
                else
                    owners[key] = file;
            }
        }

        twice.Should().BeEmpty();
    }

    /// <summary>
    ///     A4: a project on Microsoft.NET.Sdk under a Directory.Build.props with the Sdk element gets the set in a
    ///     Debug build without CI, and nothing beyond it and the build defaults.
    /// </summary>
    [Fact]
    public async Task SdkElement_OnMicrosoftNetSdk_AppliesTheRuleSetInADebugBuildWithoutCi()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);

        var result = await project
            .WithOutputType(Val.Library)
            .RecordProperties("EnforceCodeStyleInBuild", "AnalysisMode", "GenerateDocumentationFile", "TreatWarningsAsErrors")
            .AddSource("Sample.cs", UnusedPrivateMember)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("IDE0051");
        result.ShouldHaveRecordedProperty("EnforceCodeStyleInBuild", "true");
        result.ShouldHaveRecordedProperty("AnalysisMode", "None");
        // Microsoft.NET.Sdk's own values: the SDK sets neither since 6.0.
        result.ShouldHaveRecordedProperty("GenerateDocumentationFile", "false");
        result.ShouldHaveRecordedProperty("TreatWarningsAsErrors", "false");
    }

    /// <summary>A5: a project on Microsoft.NET.Sdk.Web under the same Directory.Build.props gets the defaults and the set.</summary>
    [Fact]
    public async Task SdkElement_OnMicrosoftNetSdkWeb_AppliesTheDefaultsAndTheRuleSet()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);

        var result = await project
            .WithProjectSdk(ProjectSdk.Web)
            .WithOutputType(Val.Library)
            .RecordProperties("UsingMicrosoftNETSdkWeb", "RestoreEnableAnalyzerAssets", "AnalysisMode")
            .AddSource("Sample.cs", UnusedPrivateMember)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("IDE0051");
        result.ShouldHaveRecordedProperty("UsingMicrosoftNETSdkWeb", "true");
        result.ShouldHaveRecordedProperty("RestoreEnableAnalyzerAssets", "true");
        result.ShouldHaveRecordedProperty("AnalysisMode", "None");
    }

    // 'count' breaks the naming style for private fields (IDE1006, off in the set); 'Unused' is IDE0051 (on).
    private const string UnusedMemberAndLowerCaseField = """
        namespace Consumer;

        /// <summary>Sample.</summary>
        public sealed class Sample(int start)
        {
            private readonly int count = start;

            /// <summary>Value.</summary>
            public int Value => count;

            private static int Unused() => 1;
        }
        """;

    /// <summary>A6: a rule the set turns off is not reported next to one it turns on.</summary>
    [Fact]
    public async Task Sdk_ReportsARuleThatIsOnAndNotARuleThatIsOff()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", UnusedMemberAndLowerCaseField)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("IDE0051").ShouldNotHaveWarning("IDE1006");
    }

    /// <summary>A6: a repository's own .editorconfig overrides the set.</summary>
    [Fact]
    public async Task RepositoryEditorConfig_OverridesTheRuleSet()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);
        project.AddFile(".editorconfig", """
            root = true

            [*.cs]
            dotnet_diagnostic.IDE0051.severity = none
            """);

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", UnusedMemberAndLowerCaseField)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldNotHaveWarning("IDE0051");
    }

    // CS1591 for the undocumented type, CS1573 for the parameter without a param tag; any assembly
    // without CLSCompliant is CA1014. Each is reported only where a documentation file is written, which a
    // project turns on itself since 6.0.
    private const string UndocumentedCode = """
        namespace Consumer;

        public sealed class Sample
        {
            /// <summary>Adds.</summary>
            /// <param name="a">The first.</param>
            public static int Add(int a, int b) => a + b;
        }
        """;

    /// <summary>A10: the set's keys turn the documentation warnings off in a project that writes a documentation file.</summary>
    [Fact]
    public async Task Sdk_TurnsTheDocumentationWarningsOffThroughTheSet()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);

        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("GenerateDocumentationFile", "true")
            .RecordProperties("GenerateDocumentationFile")
            .AddSource("Sample.cs", UndocumentedCode)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldNotHaveWarning("CS1591").ShouldNotHaveWarning("CS1573").ShouldNotHaveWarning("CA1014");
        result.ShouldHaveRecordedProperty("GenerateDocumentationFile", "true");
    }

    /// <summary>A10: a repository turns them on with its own keys, because no NoWarn of the SDK wins over a key.</summary>
    [Fact]
    public async Task RepositoryGlobalConfig_TurnsTheDocumentationWarningsOn()
    {
        await using var project = SdkProjectBuilder.Create(Fixture);
        project.WithProperty("GenerateDocumentationFile", "true");
        project.AddFile(".globalconfig", """
            is_global = true
            global_level = 100

            dotnet_diagnostic.CS1591.severity = warning
            dotnet_diagnostic.CS1573.severity = warning
            dotnet_diagnostic.CA1014.severity = warning
            """);

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", UndocumentedCode)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("CS1591").ShouldHaveWarning("CS1573").ShouldHaveWarning("CA1014");
    }

    private static bool IsDecidedByTheRiderFile(string id, string[] categories)
    {
        // Inspections without a category that jb reports for C# (jb 2026.3.1).
        string[] uncategorized = ["CqrsDebug", "CqrsNamingRecommendation", "NonVolatileFieldInDoubleCheckLocking", "UnusedLocalFunctionParameter"];
        if (categories.Length is 0)
            return uncategorized.Contains(id, StringComparer.Ordinal);

        if (!categories.Any(static c => c.StartsWith("CSHARP.", StringComparison.Ordinal)))
            return false;

        // Unity and Unreal inspections fire only in those projects; Rider's copies of compiler warnings
        // follow dotnet_diagnostic.CS*.severity.
        if (categories.Any(static c => c.StartsWith("CSHARP.UNITY", StringComparison.Ordinal) ||
                                       c.StartsWith("CSHARP.Unreal", StringComparison.Ordinal) ||
                                       c.StartsWith("CSHARP.CompilerWarnings", StringComparison.Ordinal)))
            return false;

        return !id.EndsWith("Compiler", StringComparison.Ordinal);
    }

    /// <summary>
    ///     The key Rider reads for an inspection id: JetBrains.Util.StringUtil.MakeUnderscoreCaseName, as
    ///     decompiled from jb 2026.3.1 on 2026-12-09, between "resharper_" and "_highlighting".
    /// </summary>
    private static string RiderKey(string id)
    {
        var builder = new StringBuilder("resharper_", id.Length + 32);
        var previousWasUpper = false;
        var atSeparator = true;
        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (!atSeparator)
                    builder.Append('_');
                atSeparator = true;
                continue;
            }

            var isUpper = char.IsUpper(c);
            if (isUpper && (!previousWasUpper || (i + 1 < id.Length && char.IsLower(id[i + 1]))) && !atSeparator)
                builder.Append('_');
            atSeparator = false;
            builder.Append(isUpper ? char.ToLowerInvariant(c) : c);
            previousWasUpper = isUpper;
        }

        return builder.Append("_highlighting").ToString();
    }

    private static IEnumerable<Decision> ReadDecisions(string path)
    {
        var comments = new List<string>();
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#'))
            {
                comments.Add(line);
                continue;
            }

            var match = SeverityLine().Match(line);
            if (match.Success)
                yield return new Decision(match.Groups["key"].Value, match.Groups["severity"].Value, [.. comments]);

            comments.Clear();
        }
    }

    [GeneratedRegex(@"^(?<key>resharper_\w+_highlighting|dotnet_diagnostic\.\w+\.severity)\s*=\s*(?<severity>\w+)\s*$")]
    private static partial Regex SeverityLine();

    [GeneratedRegex(@"^(?<key>[A-Za-z_][\w.]*)\s*=")]
    private static partial Regex KeyValue();

    private sealed record Decision(string Key, string Severity, string[] Comments);
}
