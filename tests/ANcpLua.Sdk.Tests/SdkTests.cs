using System.Text.Json;

namespace ANcpLua.Sdk.Tests;

/// <summary>
///     What ANcpLua.NET.Sdk 6 does in a consumer: a project on Microsoft.NET.Sdk under a Directory.Build.props
///     with <c>&lt;Sdk Name="ANcpLua.NET.Sdk" /&gt;</c>, the version pinned in global.json.
/// </summary>
public sealed class SdkTests(PackageFixture fixture) : SdkTestBase(fixture)
{
    // The defaults of Build/Common/Common.props and the properties of Config/Rules.props.
    private static readonly string[] s_defaults =
    [
        "RestoreEnableAnalyzerAssets",
        "RestoreUseStaticGraphEvaluation",
        "RestoreSerializeGlobalProperties",
        "Deterministic",
        "Features",
        "ReportAnalyzer",
        "ContinuousIntegrationBuild",
        "EnableNETAnalyzers",
        "EnforceCodeStyleInBuild",
        "AnalysisLevel",
        "AnalysisMode"
    ];

    // An analyzer package the SDK does not add: its analyzers reach project.assets.json only with
    // RestoreEnableAnalyzerAssets.
    private const string AnalyzerPackage = "ANcpLua.Analyzers";
    private const string AnalyzerPackageVersion = "3.2.0";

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
            .WithPackage(AnalyzerPackage, AnalyzerPackageVersion)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(environmentVariables: [.. project.GitHubEnvironmentVariables]);

        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("RestoreEnableAnalyzerAssets", "false");
        result.ShouldHaveRecordedProperty("Deterministic", "false");
        result.ShouldHaveRecordedProperty("ReportAnalyzer", "false");
        result.ShouldHaveRecordedProperty("ContinuousIntegrationBuild", "false");
        // The defaults it does not set stay.
        result.ShouldHaveRecordedProperty("RestoreUseStaticGraphEvaluation", "true");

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
            .WithPackage(AnalyzerPackage, AnalyzerPackageVersion)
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

    [Fact]
    public async Task Build_OnGitHubActions_IsAContinuousIntegrationBuild()
    {
        await using var project = CreateProject("ContinuousIntegrationBuild");

        var result = await project
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "namespace Consumer; public sealed class Sample { }")
            .BuildAsync(environmentVariables: [.. project.GitHubEnvironmentVariables]);

        result.ShouldSucceed().ShouldHaveRecordedProperty("ContinuousIntegrationBuild", "true");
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
