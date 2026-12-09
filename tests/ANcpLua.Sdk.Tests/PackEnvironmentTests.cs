using Meziantou.Framework;

namespace ANcpLua.Sdk.Tests;

/// <summary>
///     What a throwaway <c>dotnet pack</c> can start. In CI mode a pack runs the SBOM step, whose component
///     detection probes PATH for build tools of other ecosystems.
/// </summary>
public sealed class PackEnvironmentTests(PackageFixture fixture) : SdkTestBase(fixture)
{
    [Fact]
    public async Task Pack_WhenSbomIsGenerated_ReachesNoToolOutsideTheDotnetRoot()
    {
        var dotnetRoot = Path.GetDirectoryName((await DotNetSdk.GetAsync(NetSdkVersion.Net110)).Value)
                         ?? throw new InvalidOperationException("Cannot resolve dotnet root.");

        await using var tools = TemporaryDirectory.Create();
        var antLog = tools.FullPath / "ant.log";
        WriteFakeAnt(tools.FullPath, antLog);

        await using var project = SdkProjectBuilder.Create(Fixture);
        project
            .WithProperty("ContinuousIntegrationBuild", "true")
            .RecordProperties("PATH")
            .AddSource("Program.cs", "Console.WriteLine();");

        // With the fake reachable, the scan starts it although the project has no ivy.xml.
        var reachable = await project.PackAsync(
            environmentVariables: [("PATH", tools.FullPath + Path.PathSeparator + dotnetRoot)]);

        reachable.ShouldSucceed();
        Assert.True(
            File.Exists(antLog) && (await File.ReadAllTextAsync(antLog, TestContext.Current.CancellationToken))
            .Contains("-version", StringComparison.Ordinal),
            "The SBOM scan no longer starts `ant` from PATH. If that holds for the other tools as well, " +
            "the PATH that SdkProjectBuilder sets for a pack can go.");

        File.Delete(antLog);

        var result = await project.PackAsync();

        result.ShouldSucceed().ShouldHaveRecordedProperty("PATH", dotnetRoot);
        Assert.False(File.Exists(antLog), "The pack started the fake `ant`, which its PATH should not reach.");
    }

    private static void WriteFakeAnt(FullPath directory, FullPath log)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(directory / "ant.bat", $"""
                @echo ant %*>>"{log}"
                @exit /b 1

                """);
            return;
        }

        var script = directory / "ant";
        File.WriteAllText(script, $"""
            #!/bin/sh
            echo "ant $*" >> "{log}"
            exit 1

            """);
        File.SetUnixFileMode(script,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
