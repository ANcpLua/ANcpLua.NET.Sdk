using static ANcpLua.Sdk.Tests.Infrastructure.PackageFixture;

namespace ANcpLua.Sdk.Tests;

public sealed class SourceGeneratorDefaultsNet110Tests(PackageFixture fixture)
    : SourceGeneratorDefaultsTests(fixture, NetSdkVersion.Net110);

public abstract class SourceGeneratorDefaultsTests(PackageFixture fixture, NetSdkVersion dotnetSdkVersion)
    : SdkTestBase(fixture)
{
    private static readonly string[] s_recordedProperties =
    [
        "_IsSourceGeneratorProject",
        "SourceGeneratorRoslynVersion",
        "RoslynVersion",
        "EnforceExtendedAnalyzerRules"
    ];

    private SdkProjectBuilder CreateProject(string sdkName = SdkName) =>
        CreateProject(SdkImportStyle.ProjectElement, sdkName, dotnetSdkVersion, s_recordedProperties);

    [Fact]
    public async Task Build_WhenProjectNameContainsGeneratorUpperCase_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Generator.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenProjectNameContainsGeneratorLowerCase_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("sample.instrumentation.generators.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenProjectNameContainsAnalyzer_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Analyzer.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .AddSource("Analyzer.cs", "public class Analyzer { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenIsSourceGeneratorPropertyTrue_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("IsSourceGenerator", "true")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenIsRoslynComponentPropertyTrue_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("IsRoslynComponent", "true")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenProjectIsRegularLibrary_DoesNotPinRoslyn()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.csproj")
            .WithOutputType(Val.Library)
            .AddSource("Sample.cs", "public class Sample { }")
            .BuildAsync();

        result.ShouldHaveRecordedProperty("_IsSourceGeneratorProject", null);
        result.ShouldHaveRecordedProperty("SourceGeneratorRoslynVersion", null);
    }

    // The shape of ErrorOrX.Generators.Tests: a test project named after the generator it tests, on the
    // SDK, that sets nothing. It reads files, which the component rules forbid (RS1035).
    [Fact]
    public async Task Build_WhenNameContainsGeneratorAndEndsInTests_IsNoRoslynComponent()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Generators.Tests.csproj")
            .WithOutputType(Val.Library)
            .AddSource("GeneratorTests.cs", "public class GeneratorTests { }")
            .BuildAsync();

        AssertIsNoRoslynComponent(result);
    }

    // The shape of ANcpLua.Analyzers.Tests, under a name that says nothing about tests: the project file
    // sets IsTestProject.
    [Fact]
    public async Task Build_WhenNameContainsAnalyzerAndIsTestProjectIsTrue_IsNoRoslynComponent()
    {
        await using var project = CreateProject();
        project.WithPackage("xunit.v3.mtp-v2", "3.2.1");

        var result = await project
            .WithFilename("Sample.AnalyzerSpecs.csproj")
            .WithProperty("IsTestProject", "true")
            .AddSource("AnalyzerSpecs.cs", PassingTest)
            .BuildAsync();

        AssertIsNoRoslynComponent(result);
    }

    // The SDK's test variant marks the project as a test project itself.
    [Fact]
    public async Task Build_WhenTestSdkProjectNameContainsAnalyzer_IsNoRoslynComponent()
    {
        await using var project = CreateProject(SdkTestName);

        var result = await project
            .WithFilename("Sample.AnalyzerSpecs.csproj")
            .AddSource("AnalyzerSpecs.cs", PassingTest)
            .BuildAsync();

        AssertIsNoRoslynComponent(result);
    }

    // IsRoslynComponent is a decision of the project; the test-project exclusion covers only the name check.
    [Fact]
    public async Task Build_WhenNameEndsInTestsAndIsRoslynComponentIsTrue_DefaultsRoslynVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Generators.Tests.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("IsRoslynComponent", "true")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        AssertUsesDefaultRoslynVersion(result);
        result.ShouldHaveRecordedProperty("EnforceExtendedAnalyzerRules", "true");
    }

    [Fact]
    public async Task Build_WhenSourceGeneratorRoslynVersionIsExplicit_UsesExplicitVersion()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Generator.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("SourceGeneratorRoslynVersion", "4.11.0")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        result.ShouldHaveRecordedProperty("_IsSourceGeneratorProject", "true");
        result.ShouldHaveRecordedProperty("SourceGeneratorRoslynVersion", "4.11.0");
    }

    [Fact]
    public async Task Build_WhenCentralPackageManagementEnabled_UsesVersionOverride()
    {
        await using var project = CreateProject();

        project.AddFile("Directory.Packages.props", """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
              </PropertyGroup>
            </Project>
            """);

        var result = await project
            .WithFilename("Sample.Generator.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("ManagePackageVersionsCentrally", "true")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        result.ShouldSucceed();
        AssertUsesDefaultRoslynVersion(result);
    }

    [Fact]
    public async Task Build_WhenDisableImplicitRoslynPackageReferenceTrue_SkipsImplicitPackage()
    {
        await using var project = CreateProject();

        var result = await project
            .WithFilename("Sample.Generator.csproj")
            .WithOutputType(Val.Library)
            .WithTargetFramework(Tfm.NetStandard20)
            .WithProperty("DisableImplicitRoslynPackageReference", "true")
            .AddSource("Gen.cs", "public class Gen { }")
            .BuildAsync();

        result.ShouldHaveRecordedProperty("_IsSourceGeneratorProject", "true");
        result.ShouldHaveRecordedProperty("SourceGeneratorRoslynVersion", GetRequiredRecordedProperty(result, "RoslynVersion"));
        Assert.DoesNotContain(result.GetMsBuildItems("PackageReference"),
            static item => item.Contains("Microsoft.CodeAnalysis.CSharp", StringComparison.Ordinal));
    }

    private const string PassingTest = """
        public class AnalyzerSpecs
        {
            [Fact]
            public void Holds() => Assert.True(true);
        }
        """;

    private static void AssertIsNoRoslynComponent(BuildResult result)
    {
        result.ShouldSucceed();
        result.ShouldHaveRecordedProperty("_IsSourceGeneratorProject", null);
        result.ShouldHaveRecordedProperty("SourceGeneratorRoslynVersion", null);
        result.ShouldHaveRecordedProperty("EnforceExtendedAnalyzerRules", null);
        Assert.DoesNotContain(result.GetMsBuildItems("PackageReference"),
            static item => item.Contains("Microsoft.CodeAnalysis.CSharp", StringComparison.Ordinal));
    }

    private static void AssertUsesDefaultRoslynVersion(BuildResult result)
    {
        result.ShouldHaveRecordedProperty("_IsSourceGeneratorProject", "true");
        result.ShouldHaveRecordedProperty("SourceGeneratorRoslynVersion", GetRequiredRecordedProperty(result, "RoslynVersion"));
        Assert.Contains(result.GetMsBuildItems("PackageReference"),
            static item => item.Contains("Microsoft.CodeAnalysis.CSharp", StringComparison.Ordinal));
    }

    private static string GetRequiredRecordedProperty(BuildResult result, string propertyName)
    {
        var value = result.GetRecordedProperty(propertyName);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{propertyName} was not recorded.");

        return value;
    }
}
