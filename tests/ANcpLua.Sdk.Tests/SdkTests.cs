using System.Text.Json;
using System.Xml.Linq;

namespace ANcpLua.Sdk.Tests;

/// <summary>
///     What ANcpLua.NET.Sdk 6 does in a consumer: a project on Microsoft.NET.Sdk under a Directory.Build.props
///     with <c>&lt;Sdk Name="ANcpLua.NET.Sdk" /&gt;</c>, the version pinned in global.json.
/// </summary>
public sealed class SdkTests(PackageFixture fixture) : SdkTestBase(fixture)
{
    // The defaults and language conventions of Build/Common/Common.props and the properties of Config/Rules.props.
    private static readonly string[] s_defaults =
    [
        "RestoreEnableAnalyzerAssets",
        "RestoreUseStaticGraphEvaluation",
        "RestoreSerializeGlobalProperties",
        "Deterministic",
        "Features",
        "ReportAnalyzer",
        "ContinuousIntegrationBuild",
        "LangVersion",
        "Nullable",
        "ImplicitUsings",
        "GenerateDocumentationFile",
        "TreatWarningsAsErrors",
        "MSBuildTreatWarningsAsErrors",
        "EnableNETAnalyzers",
        "EnforceCodeStyleInBuild",
        "AnalysisLevel",
        "AnalysisMode"
    ];

    // An unused private member: IDE0051, a rule the set turns on.
    private const string UnusedPrivateMember = """
        namespace Consumer;

        /// <summary>Sample.</summary>
        public sealed class Sample
        {
            private static int Unused() => 1;
        }
        """;

    // The analyzer package the SDK installs in every C# project (since 6.1): its analyzers reach project.assets.json
    // only with RestoreEnableAnalyzerAssets.
    private const string AnalyzerPackage = "ANcpLua.Ward";

    [Fact]
    public async Task Build_SetsTheBuildAndRestoreDefaultsAndTheRuleSetProperties()
    {
        await using var project = CreateProject(s_defaults);

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync();

        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("RestoreEnableAnalyzerAssets", "true");
        result.ShouldHaveRecordedProperty("RestoreUseStaticGraphEvaluation", "true");
        result.ShouldHaveRecordedProperty("RestoreSerializeGlobalProperties", "true");
        result.ShouldHaveRecordedProperty("Deterministic", "true");
        result.ShouldHaveRecordedProperty("Features", "strict");
        result.ShouldHaveRecordedProperty("ReportAnalyzer", "true");
        result.ShouldHaveRecordedProperty("ContinuousIntegrationBuild", null);
        result.ShouldHaveRecordedProperty("LangVersion", "latest");
        result.ShouldHaveRecordedProperty("Nullable", "enable");
        result.ShouldHaveRecordedProperty("ImplicitUsings", "enable");
        result.ShouldHaveRecordedProperty("GenerateDocumentationFile", "true");
        // A Debug build without CI keeps warnings as warnings: Microsoft.NET.Sdk's own false.
        result.ShouldHaveRecordedProperty("TreatWarningsAsErrors", "false");
        result.ShouldHaveRecordedProperty("EnableNETAnalyzers", "true");
        result.ShouldHaveRecordedProperty("EnforceCodeStyleInBuild", "true");
        result.ShouldHaveRecordedProperty("AnalysisLevel", "latest");
        result.ShouldHaveRecordedProperty("AnalysisMode", "None");
    }

    [Fact]
    public async Task Build_WhenTheProjectSetsADefault_KeepsItsOwnValue()
    {
        await using var project = CreateProject(s_defaults);

        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("RestoreEnableAnalyzerAssets", "false")
            .WithProperty("Deterministic", "false")
            .WithProperty("ReportAnalyzer", "false")
            .WithProperty("ContinuousIntegrationBuild", "false")
            .WithProperty("LangVersion", "13")
            .WithProperty("Nullable", "disable")
            .WithProperty("ImplicitUsings", "disable")
            .WithProperty("GenerateDocumentationFile", "false")
            .WithProperty("TreatWarningsAsErrors", "false")
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(environmentVariables: [.. project.GitHubEnvironmentVariables]);

        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("RestoreEnableAnalyzerAssets", "false");
        result.ShouldHaveRecordedProperty("Deterministic", "false");
        result.ShouldHaveRecordedProperty("ReportAnalyzer", "false");
        result.ShouldHaveRecordedProperty("ContinuousIntegrationBuild", "false");
        result.ShouldHaveRecordedProperty("LangVersion", "13");
        result.ShouldHaveRecordedProperty("Nullable", "disable");
        result.ShouldHaveRecordedProperty("ImplicitUsings", "disable");
        result.ShouldHaveRecordedProperty("GenerateDocumentationFile", "false");
        // On GitHub Actions the SDK would set true; the project's false stays.
        result.ShouldHaveRecordedProperty("TreatWarningsAsErrors", "false");
        // The defaults it does not set stay.
        result.ShouldHaveRecordedProperty("RestoreUseStaticGraphEvaluation", "true");
        result.ShouldHaveRecordedProperty("MSBuildTreatWarningsAsErrors", "true");

        using var assets = await ReadAssetsAsync(project);
        var restore = assets.RootElement.GetProperty("project").GetProperty("restore");
        Assert.False(restore.TryGetProperty("restoreEnableAnalyzerAssets", out var enabled) && enabled.GetBoolean());
        Assert.False(AnalyzerEntry(assets).TryGetProperty("analyzers", out _));
    }

    [Fact]
    public async Task Build_RecordsTheAnalyzersOfAPackageInProjectAssetsJson()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync();

        result.ShouldSucceed();

        using var assets = await ReadAssetsAsync(project);
        var restore = assets.RootElement.GetProperty("project").GetProperty("restore");
        Assert.True(restore.TryGetProperty("restoreEnableAnalyzerAssets", out var enabled) && enabled.GetBoolean());
        Assert.True(AnalyzerEntry(assets).TryGetProperty("analyzers", out var analyzers));
        Assert.Contains(
            analyzers.EnumerateObject().Select(static asset => asset.Name),
            static path => path.StartsWith("analyzers/dotnet/", StringComparison.Ordinal)
                           && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    }

    private const string SwallowedException = """
        namespace Consumer;

        /// <summary>A catch-all that drops the exception (Ward's WD1001).</summary>
        public static class Sample
        {
            /// <summary>Runs the action.</summary>
            public static void Run(System.Action action)
            {
                try { action(); } catch { }
            }
        }
        """;

    [Fact]
    public async Task Build_InstallsWard_AndItReports()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", SwallowedException)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("WD1001");
    }

    [Fact]
    public async Task Build_WithCentralPackageManagement_InstallsWardAsAGlobalPackageReference()
    {
        await using var project = CreateProject();
        project.AddFile("Directory.Packages.props", """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
            </Project>
            """);

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", SwallowedException)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("WD1001");
        using var assets = await ReadAssetsAsync(project);
        Assert.True(AnalyzerEntry(assets).TryGetProperty("analyzers", out _));
    }

    [Fact]
    public async Task Build_WithWardOff_KeepsThePackageAndRunsNoWardRule()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("Ward", "off")
            .AddSource("Sample.cs", SwallowedException)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldNotHaveWarning("WD1001");
        using var assets = await ReadAssetsAsync(project);
        Assert.True(AnalyzerEntry(assets).TryGetProperty("analyzers", out _));
    }

    [Fact]
    public async Task Build_OfWardsOwnPackage_DoesNotReferenceItself()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("PackageId", "ANcpLua.Ward")
            .AddSource("Sample.cs", "namespace Consumer; /// <summary>A type.</summary> public sealed class Sample { }")
            .BuildAsync();

        result.ShouldSucceed();
        using var assets = await ReadAssetsAsync(project);
        Assert.DoesNotContain(
            assets.RootElement.GetProperty("targets").GetProperty(Tfm.Net110).EnumerateObject().Select(static e => e.Name),
            static name => name.StartsWith(AnalyzerPackage + "/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Build_OnGitHubActions_IsAContinuousIntegrationBuildThatTreatsWarningsAsErrors()
    {
        await using var project = CreateProject("ContinuousIntegrationBuild", "TreatWarningsAsErrors", "MSBuildTreatWarningsAsErrors");

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(environmentVariables: [.. project.GitHubEnvironmentVariables]);

        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("ContinuousIntegrationBuild", "true");
        result.ShouldHaveRecordedProperty("TreatWarningsAsErrors", "true");
        result.ShouldHaveRecordedProperty("MSBuildTreatWarningsAsErrors", "true");
    }

    [Fact]
    public async Task Build_InRelease_TurnsACompilerWarningIntoAnError()
    {
        await using var project = CreateProject();

        // MSBuildTreatWarningsAsErrors alone also fails the build, so it is off here: the compiler's error
        // comes from TreatWarningsAsErrors, which the SDK sets in Release.
        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("MSBuildTreatWarningsAsErrors", "false")
            .AddSource("Sample.cs", UnusedPrivateMember)
            .BuildAsync(["--configuration", "Release"]);

        Assert.True(result.HasError("IDE0051"), result.Output);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("true", await EvaluateAsync(project, "TreatWarningsAsErrors", "-p:Configuration=Release"));
    }

    [Fact]
    public async Task Build_InRelease_TurnsAnMSBuildWarningIntoAnError()
    {
        await using var project = CreateProject();

        // TreatWarningsAsErrors is off here, so the error comes from MSBuildTreatWarningsAsErrors.
        var result = await project
            .WithOutputType(Val.Library)
            .WithProperty("TreatWarningsAsErrors", "false")
            .WithAdditionalProjectElement(CustomWarningTarget())
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(["--configuration", "Release"]);

        Assert.True(result.OutputContains("error : CustomWarning"), result.Output);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("true", await EvaluateAsync(project, "MSBuildTreatWarningsAsErrors", "-p:Configuration=Release"));
    }

    /// <summary>
    ///     A PackageReference to the SDK brought the rule set until 5.1. Since 6.0 it would build without it and
    ///     without a word, and Renovate merges an ANcpLua.* major on green CI, so the build fails and names the move.
    /// </summary>
    [Fact]
    public async Task Build_WhenAProjectReferencesTheSdkAsAPackage_FailsAndNamesTheMove()
    {
        await using var project = CreateProject();

        var result = await project
            .WithoutSdkElement()
            .WithOutputType(Val.Library)
            .WithPackage(PackageFixture.SdkName, Fixture.Version)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(["--configuration", "Release"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("ANCPSDK004", result.Output, StringComparison.Ordinal);
        Assert.Contains("Moving to 6.0", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    ///     A 5.x project names the SDK as its project SDK. After a global.json bump to 6.0 it has no Microsoft.NET.Sdk,
    ///     and the first error was MSB4184 from the SDK-version check; now it is one that names the move, also before a
    ///     target the project lacks.
    /// </summary>
    [Theory]
    [InlineData("build")]
    [InlineData("pack")]
    public async Task Command_WhenAProjectNamesTheSdkAsItsProjectSdk_FailsAndNamesTheMove(string command)
    {
        await using var project = CreateProject();

        project
            .WithoutSdkElement()
            .WithProjectSdk(PackageFixture.SdkName)
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }");

        var (exitCode, output) = await project.RunDotnetAsync(command, project.ProjectFilename);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("ANCPSDK003", output, StringComparison.Ordinal);
        Assert.Contains("Moving to 6.0", output, StringComparison.Ordinal);
        Assert.DoesNotContain("MSB4184", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_InDebugWithoutCi_KeepsWarningsAsWarnings()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .WithAdditionalProjectElement(CustomWarningTarget())
            .AddSource("Sample.cs", UnusedPrivateMember)
            .BuildAsync(["--configuration", "Debug"]);

        result.ShouldSucceed().ShouldHaveWarning("IDE0051");
        Assert.True(result.OutputContains("warning : CustomWarning"), result.Output);
    }

    /// <summary>
    ///     LangVersion reaches a netstandard2.0 project, which would otherwise compile as C# 7.3: analyzer and generator
    ///     projects of Ward and ErrorOrX target it.
    /// </summary>
    [Fact]
    public async Task Build_NetStandard20Library_CompilesWithTheLatestLanguageVersion()
    {
        await using var project = CreateProject("LangVersion", "Nullable", "ImplicitUsings");

        var result = await project
            .WithTargetFramework(Tfm.NetStandard20)
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", """
                namespace Consumer;

                /// <summary>A file-scoped namespace (C# 10), a nullable annotation and a collection expression (C# 12).</summary>
                public static class Sample
                {
                    /// <summary>Values.</summary>
                    public static int[] Values(string? name) => name is null ? [] : [name.Length];
                }
                """)
            .BuildAsync();

        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("LangVersion", "latest");
        result.ShouldHaveRecordedProperty("Nullable", "enable");
        result.ShouldHaveRecordedProperty("ImplicitUsings", "enable");
    }

    [Fact]
    public async Task Build_WithFeaturesStrict_ReportsCS7023()
    {
        await using var project = CreateProject();

        var result = await project
            .AddSource("sample.cs", """
                var o = new object();
                if (o is Math) // CS7023: the second operand of an 'is' or 'as' operator may not be static type 'Math'
                {
                }
                """)
            .BuildAsync();

        Assert.True(result.HasWarning("CS7023"), result.Output);
    }

    /// <summary>
    ///     The Sdk element reaches a JavaScript project under the same Directory.Build.props, which takes no C#
    ///     setting: nami's nami.mcp.esproj failed its restore with NU1012 when one reached it (2026-12-10).
    /// </summary>
    [Fact]
    public async Task EsProj_UnderTheSameDirectoryBuildProps_GetsNoCSharpSettingAndRestores()
    {
        await using var project = CreateProject("RestoreEnableAnalyzerAssets", "AnalysisMode");
        project.AddJavaScriptProject("web/web.esproj");

        var csharp = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync();
        csharp.ShouldSucceed()
            .ShouldHaveRecordedProperty("RestoreEnableAnalyzerAssets", "true")
            .ShouldHaveRecordedProperty("AnalysisMode", "None");

        var restore = await project.RunDotnetAsync("restore", "web/web.esproj");
        Assert.True(restore.ExitCode is 0, restore.Output);
        Assert.DoesNotContain("NU1012", restore.Output, StringComparison.Ordinal);

        // The SDK's files are imported, so the absence below is the guard's doing, not a missing import.
        var preprocess = await project.RunDotnetAsync("msbuild", "web/web.esproj", "-preprocess:web/preprocessed.xml");
        Assert.True(preprocess.ExitCode is 0, preprocess.Output);
        var preprocessed = await File.ReadAllTextAsync(project.RootFolder / "web" / "preprocessed.xml", TestContext.Current.CancellationToken);
        Assert.Contains("Build/Common/Common.props", preprocessed.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Contains("Config/Rules.props", preprocessed.Replace('\\', '/'), StringComparison.Ordinal);

        // Every property the SDK sets, and the rule set's files, have the value the .esproj has without the SDK.
        var withSdk = await EvaluateJavaScriptProjectAsync(project);
        var withoutSdk = await EvaluateJavaScriptProjectAsync(project.WithoutSdkElement());
        Assert.Equal(withoutSdk, withSdk);
        Assert.DoesNotContain("ANcpLua", withSdk, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> EvaluateJavaScriptProjectAsync(SdkProjectBuilder project)
    {
        string[] arguments =
        [
            "msbuild", "web/web.esproj", "-getItem:EditorConfigFiles",
            .. s_defaults.Select(static property => "-getProperty:" + property)
        ];
        var evaluation = await project.RunDotnetAsync(arguments);
        Assert.True(evaluation.ExitCode is 0, evaluation.Output);
        return evaluation.Output[evaluation.Output.IndexOf('{', StringComparison.Ordinal)..].Trim();
    }

    [Fact]
    public async Task Build_WhenAProjectOnMtpReferencesMicrosoftNetTestSdk_FailsWithThePolicy()
    {
        await using var project = CreateProject();

        var result = await project
            .WithProperty("UseMicrosoftTestingPlatform", "true")
            .WithPackage("Microsoft.NET.Test.Sdk", "18.13.0")
            .AddSource("Program.cs", "System.Console.WriteLine();")
            .BuildAsync();

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("POLICY: Microsoft.NET.Test.Sdk banned when UseMicrosoftTestingPlatform=true", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_WhenAProjectWithoutMtpReferencesMicrosoftNetTestSdk_Succeeds()
    {
        await using var project = CreateProject();

        var result = await project
            .WithOutputType(Val.Library)
            .WithPackage("Microsoft.NET.Test.Sdk", "18.13.0")
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync();

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Build_WhenRunInDebugWithLocalEditorConfig_EnforcesCodeStyle()
    {
        await using var project = CreateProject();

        project.AddFile(".editorconfig", """
            root = true

            [*.cs]
            csharp_style_expression_bodied_local_functions = true
            dotnet_diagnostic.IDE0061.severity = warning
            """);

        var result = await project
            .AddSource("Program.cs", """
                _ = "";

                sealed class Sample
                {
                    public static void A()
                    {
                        B();

                        static void B()
                        {
                            System.Console.WriteLine();
                        }
                    }
                }

                """)
            .BuildAsync(["--configuration", "Debug"]);

        // The rule set enforces code style in every configuration, so a laptop's Debug build and CI agree.
        result.HasWarning("IDE0061").Should().BeTrue();
        result.HasError().Should().BeFalse();
    }

    [Fact]
    public async Task Build_WhenLocalEditorConfigRaisesARule_OverridesTheRuleSet()
    {
        await using var project = CreateProject();

        project.AddFile(".editorconfig", """
            root = true

            [*.cs]
            csharp_style_expression_bodied_local_functions = true
            dotnet_diagnostic.IDE0061.severity = error
            """);

        var result = await project
            .AddSource("Program.cs", """
                sealed class Sample
                {
                    public static void A()
                    {
                        B();

                        static void B()
                        {
                            System.Console.WriteLine();
                        }
                    }
                }
                """)
            .BuildAsync(["--configuration", "Release"]);

        result.HasError("IDE0061").Should().BeTrue();
    }

    [Fact]
    public async Task Build_WhenCodeIsValidExpression_ProducesNoWarnings()
    {
        await using var project = CreateProject();

        var result = await project
            .AddSource("Program.cs", """
                A();

                static void A()
                {
                    System.Console.WriteLine();
                }
                """)
            .BuildAsync(["--configuration", "Release"]);

        Assert.False(result.HasWarning(), result.Output);
        Assert.False(result.HasError(), result.Output);
    }

    [Fact]
    public async Task Build_WhenExpressionValueIsNeverUsed_DoesNotReportWarning()
    {
        await using var project = CreateProject();

        var result = await project
            .AddSource("Program.cs", """
                var sb = new System.Text.StringBuilder();
                sb.AppendLine();

                """)
            .BuildAsync(["--configuration", "Release"]);

        Assert.False(result.HasWarning(), result.Output);
        Assert.False(result.HasError(), result.Output);
    }

    [Fact]
    public async Task Build_WhenTypeIsFileLocal_DoesNotReportCA1708()
    {
        await using var project = CreateProject();

        project.AddSource("Sample1.cs", """
            System.Console.WriteLine();

            class A {}

            file class Sample
            {
            }
            """);

        var result = await project
            .AddSource("Sample2.cs", """
                class B {}

                file class sample
                {
                }
                """)
            .BuildAsync(["--configuration", "Release"]);

        Assert.False(result.HasError("CA1708"));
        Assert.False(result.HasWarning("CA1708"));
    }

    // A target that reports an MSBuild warning before Build.
    private static XElement CustomWarningTarget() =>
        new("Target", new XAttribute("Name", "Custom"), new XAttribute("BeforeTargets", "Build"),
            new XElement("Warning", new XAttribute("Text", "CustomWarning")));

    // A property's value as MSBuild evaluates the project with the given arguments.
    private static async Task<string> EvaluateAsync(SdkProjectBuilder project, string property, params string[] arguments)
    {
        var (exitCode, output) = await project.RunDotnetAsync(
            ["msbuild", project.ProjectFilename, "-getProperty:" + property, .. arguments]);
        Assert.True(exitCode is 0, output);
        return output.Trim();
    }

    private static async Task<JsonDocument> ReadAssetsAsync(SdkProjectBuilder project)
    {
        var text = await File.ReadAllTextAsync(
            project.RootFolder / "obj" / "project.assets.json",
            TestContext.Current.CancellationToken);
        return JsonDocument.Parse(text);
    }

    private static JsonElement AnalyzerEntry(JsonDocument assets) =>
        assets.RootElement.GetProperty("targets").GetProperty(Tfm.Net110).EnumerateObject()
            .Single(static entry => entry.Name.StartsWith(AnalyzerPackage + "/", StringComparison.OrdinalIgnoreCase))
            .Value;
}
