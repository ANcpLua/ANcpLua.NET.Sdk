# CLAUDE.md - ANcpLua.Sdk.Tests

SDK behavior tests: pack the SDK, build throwaway consumers against it, assert on the result.

## Commands

```bash
# Run all tests
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj

# Run with filter (xUnit v3 MTP syntax)
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj --filter-method "*EsProj*"

# Run specific test class
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj --filter-class "*RuleSetTests"
```

## Test Architecture

`SdkProjectBuilder` writes a consumer in the 6.0 shape: `global.json` with the .NET SDK this repository's
`global.json` pins (`rollForward` `disable`, built by the `dotnet` host that runs the tests; `DotNetSdk`) and the
packed version under `msbuild-sdks`, a `Directory.Build.props` with `<Sdk Name="ANcpLua.NET.Sdk" />`, and a project on
`Microsoft.NET.Sdk` that sets nothing the SDK sets (so `ImplicitUsings` and `Nullable` come from the SDK):

```csharp
await using var project = SdkProjectBuilder.Create(fixture);
var result = await project
    .WithOutputType(Val.Library)
    .AddSource("sample.cs", "public class Sample { }")
    .BuildAsync();
result.ShouldSucceed();
```

`WithProjectSdk(ProjectSdk.Web)` puts the project on `Microsoft.NET.Sdk.Web`; `AddJavaScriptProject`
adds an `.esproj` under the same `Directory.Build.props`; `WithoutSdkElement` builds the same tree
without the SDK, as a baseline; `RunDotnetAsync` runs any `dotnet` command (restore, `msbuild
-getProperty`) in the tree, with environment variables if given. A child process starts without any of the
variables the CI detection reads (`SdkProjectBuilder.CiVariables`), and a file is written only when its
content changes, so a second `BuildAsync` on the same builder is an incremental build.

## Test Classes

| Class            | Purpose |
|------------------|---------|
| `SdkTests`       | The defaults and language conventions, a project's own value, warnings as errors in CI and Release, CI detection per build service, a CI build after a Debug build compiling again, a nested restore in a solution build, `LangVersion` in a `netstandard2.0` project, analyzer assets, the banned APIs (also next to a project's own BannedApiAnalyzers), an `.esproj` next to a C# project, the VSTest check, the migration errors for a package reference (ANCPSDK004, also with `ExcludeAssets`) and a project SDK (ANCPSDK003), and code-style behaviour in Debug and Release |
| `RuleSetTests`   | The shared rule set: every Rider inspection decided, a fix or a reason on every rule, each key once, and the set reaching projects on `Microsoft.NET.Sdk` and `.Web` (`docs/specs/shared-rule-set.md`) |
| `TemplatesTests` | The templates package: its files, the stamped versions, and a scaffolded solution that builds against the packed SDK |

### Fixture Pattern

`PackageFixture` packs every `src/*.csproj` once per run (in CI it copies the packages the pack job
built, from `NUGET_DIRECTORY`); all tests share them.
