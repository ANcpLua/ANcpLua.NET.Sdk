# CLAUDE.md - ANcpLua.Sdk.Tests

Full SDK behavior test suite validating all SDK features end-to-end.

## Commands

```bash
# Run all tests
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj

# Run with filter (xUnit v3 MTP syntax)
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj --filter-method "*BannedApi*"

# Run specific test class
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj --filter-class "*Sdk110RootTests"
```

## Test Architecture

Tests use `SdkProjectBuilder` to create isolated .NET projects and validate SDK behavior:

```csharp
await using var project = SdkProjectBuilder.Create(fixture);
var result = await project
    .WithOutputType(Val.Library)
    .AddSource("sample.cs", "public class Sample { }")
    .BuildAsync();
result.ShouldSucceed();
```

## Test Classes

| Class                            | Purpose                                                           |
|----------------------------------|-------------------------------------------------------------------|
| `Sdk110RootTests` / `Sdk110InnerTests` / `Sdk110DirectoryBuildPropsTests` | Core SDK features per import style |
| `BannedApiTests`                 | BannedApiAnalyzers enforcement                                    |
| `RuleSetTests`                   | The shared rule set: every Rider inspection decided, a fix or a reason on every rule, each key once, and the set reaching a project with and without the SDK (`docs/specs/shared-rule-set.md`) |
| `MtpDetectionTests`              | Microsoft Testing Platform auto-detection                         |
| `SourceGeneratorDefaultsTests`   | Auto-pin Microsoft.CodeAnalysis.CSharp for generators             |

## Key Test Patterns

### SdkImportStyle Variants

Tests run with 3 SDK import styles to ensure all work correctly:

- `ProjectElement`: `<Project Sdk="ANcpLua.NET.Sdk">`
- `SdkElement`: `<Sdk Name="ANcpLua.NET.Sdk" />`
- `SdkElementDirectoryBuildProps`: SDK in Directory.Build.props

### PATH of a pack

`PackAsync` runs `dotnet pack` with a PATH that holds the dotnet root alone. In CI mode a pack runs the
SBOM step, and its component detection starts `ant -version`, `mvn --version`, `pip --version` and
`python -m pip --version` from PATH on every scan, whatever the project contains; the task has no
parameter that limits the detectors (Microsoft.Sbom.Targets 4.1.5 and 4.1.13, measured 2026-12-09). On a
Mac where `ant` was another vendor's quarantined CLI, each pack raised a Gatekeeper dialog and the suite
waited for a click. A pack that needs a tool from the machine (`ant`, for one, in
`PackEnvironmentTests`) passes its own `PATH` in `environmentVariables`. `PackEnvironmentTests` fails
once the scan stops starting `ant`; check the other three tools then and remove the PATH override in
`SdkProjectBuilder`.

### Fixture Pattern

`PackageFixture` provides shared SDK packages — built once at test run start,
shared across all tests.
