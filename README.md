[![NuGet](https://img.shields.io/nuget/v/ANcpLua.NET.Sdk?label=NuGet&color=0891B2)](https://www.nuget.org/packages/ANcpLua.NET.Sdk/)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-7C3AED)](https://dotnet.microsoft.com/download/dotnet/11.0)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE.txt)

# ANcpLua.NET.Sdk

Opinionated MSBuild SDK for .NET projects.

## Quick Start

`global.json`:

```json
{
  "sdk": {
    "version": "11.0.100",
    "rollForward": "latestFeature"
  },
  "msbuild-sdks": {
    "ANcpLua.NET.Sdk": "5.0.0",
    "ANcpLua.NET.Sdk.Web": "5.0.0",
    "ANcpLua.NET.Sdk.Test": "5.0.0"
  },
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

The `test` entry makes `dotnet test` run the test projects on Microsoft.Testing.Platform, which the
xUnit v3 setup of `ANcpLua.NET.Sdk.Test` uses. Without it, `dotnet test` stops with "Testing with VSTest
target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later".

Requires .NET SDK 11.0.100 or later. On an older SDK (for example when `global.json` doesn't pin
`sdk.version`), a project that declares no target framework gets the SDK's `net11.0` default, so restore
stops with `NETSDK1045` (the SDK can't target .NET 11.0) before the SDK's own check runs. A project that
targets an older framework, such as `net10.0`, gets past restore and stops with
`POLICY: .NET SDK 11.0.100+ required`.

```xml
<!-- Library -->
<Project Sdk="ANcpLua.NET.Sdk"></Project>

<!-- Console app or worker service: without OutputType Exe the project builds as a library,
     and top-level statements fail with CS8805 -->
<Project Sdk="ANcpLua.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
</Project>

<!-- Web API -->
<Project Sdk="ANcpLua.NET.Sdk.Web"></Project>

<!-- Test (the SDK sets OutputType Exe) -->
<Project Sdk="ANcpLua.NET.Sdk.Test"></Project>
```

### Central Package Management is mandatory

All variants force `<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>` (and the
enforcement target errors if a consumer overrides it). Every consuming repo must ship a
`Directory.Packages.props` at or above the consumer's directory — even an empty one suffices:

```xml
<!-- Directory.Packages.props -->
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
</Project>
```

Without it, restore fails with `NU1015: The following PackageReference item(s) do not have a version
specified` on the packages the SDK injects as `GlobalPackageReference`, which only resolves through CPM
(`src/Build/Common/GlobalPackages.props`): `ANcpLua.Analyzers` and
`Microsoft.CodeAnalysis.BannedApiAnalyzers` in every project, `Microsoft.Sbom.Targets` in packable
projects (unless `GenerateSBOM` is `false`), and `AwesomeAssertions.Analyzers` in test projects.

## The rule set, with or without the SDK

`src/Config/Rules.props` and the `.editorconfig` files beside it decide what the compiler, the .NET
analyzers and Rider (`jb inspectcode`) report as a warning. A rule is on, with the text edit that
fixes it named above it, or off, with the reason; the set has no suggestions. Rules that catch
defects or move code toward exhaustive matching, immutability and static functions are on; naming,
formatting, API-design conventions and other cosmetic or house-style rules are off. Where the build
reports a concern, Rider's inspection for it is off. [docs/specs/shared-rule-set.md](docs/specs/shared-rule-set.md)
has the curation and the measurements.

Projects on this SDK have the set. A repository that does not use the SDK gets the set, and nothing
else of the SDK, by referencing the package (4.2.1 or later):

```xml
<!-- Directory.Packages.props -->
<ItemGroup>
  <GlobalPackageReference Include="ANcpLua.NET.Sdk" Version="4.2.1" />
</ItemGroup>
```

To deviate, set the rule in the repository's own `.editorconfig` under `[*.cs]`; it overrides the set
in the build and in Rider.

## Moving to 5.0

5.0 removes the npm restore that the SDK could run before a NuGet restore: `Build/Common/Npm.targets`
with the targets `NpmRestore` and `NpmInstall`, the `NpmPackageFile` item and the properties
`EnableDefaultNpmPackageFile`, `NpmRestoreLockedMode` and `NpmCacheDirectory`. It was opt-in and came
with the SDK's first commit; no repository in the ANcpLua organization had opted in (GitHub code
search, 2026-12-10), and 24 of its 30 tests failed on a machine without npm.

A project that never set `EnableDefaultNpmPackageFile` and declares no `NpmPackageFile` item changes
nothing but the version number. For a project that opted in, nothing restores `node_modules` any
more, and the SDK does not report that the property or the item is ignored. Give that project a
target of its own, with the package manager it uses:

```xml
<Target Name="RestoreJsPackages" BeforeTargets="Restore;CollectPackageReferences"
        Inputs="package.json" Outputs="node_modules/.install-stamp">
  <Exec Command="bun install" />
  <Touch Files="node_modules/.install-stamp" AlwaysCreate="true" />
</Target>
```

The target runs on `dotnet restore` and `dotnet build`, for the project and for a solution that
contains it, and the stamp file keeps it from running again until `package.json` changes (checked
2026-12-10 with bun 1.4.5 on .NET SDK 11.0.101). With npm the command is `npm install`, or `npm ci`
where the lock file must stay as committed.

## Moving to 4.0

4.0 moves the version truth to .NET 11: .NET SDK 11.0.100, Roslyn 5.12.0, ANcpLua.Analyzers 3.0.0,
the 11.0 runtime and ASP.NET Core packages (`DotNetRuntimeVersion` 11.0.0), Microsoft.Extensions 11.0.1,
Basic.Reference.Assemblies 1.8.15, and a `net11.0` default for projects that declare no target framework.
ANcpLua.Analyzers 3.0.0 is compiled against Roslyn 5.12, so an older compiler reports CS9057 and runs
none of its rules — that is why the SDK now requires SDK 11.

Renovate opens one `dotnet-11` PR per consumer that moves `sdk.version` and the `msbuild-sdks` entries
together. Finish that PR on its branch:

1. **Target framework.** Change `net10.0` to `net11.0` (keep `netstandard2.0` for analyzers and
   generators). Packages pinned to `$(AspNetCoreVersion)` or `$(DotNetRuntimeVersion)` are 11.0 now and
   restore only for `net11.0` (NU1202 otherwise). `net11.0` defaults to C# 15; don't add `LangVersion`.
2. **Other .NET 10 pins.** A `mise.toml` `dotnet` line, `dotnet-version`/container images in CI and
   Dockerfiles (`mcr.microsoft.com/dotnet/*:10.0` to `11.0`).
3. **Local overrides.** In a repo-local `Version.props`, delete entries that are now equal to or below
   the SDK's values.
4. **New findings.** Build with `-c Release` (warnings are errors there). The usual ones:
   - `IDE0028`: collection initializers with constructor arguments become C# 15 collection expression
     arguments: `new HashSet<string>(StringComparer.Ordinal) { "a" }` becomes
     `[with(StringComparer.Ordinal), "a"]`. A `Dictionary` takes `with(...)` only with no elements
     (`CS9215` otherwise), so fill it after creating it. `dotnet format style --diagnostics IDE0028`
     applies the fix.
   - CA rules are on or off one by one (see `src/Config/Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig` and "The rule set" above); a rule that a later SDK adds stays off until it is decided.
   - Analyzer or generator projects that compile against Roslyn 5.12 get `ITypeSymbol.IsUnion`,
     `IsClosed`, `GetClosedDerivedTypeInfo` and `UnionCaseTypes` as stable APIs; drop
     `RSEXPERIMENTAL006` suppressions and `LanguageVersion.Preview` workarounds for C# 15.

## Documentation

- **[ANcpLua.Analyzers rules](https://github.com/ANcpLua/ANcpLua.Analyzers/blob/main/README.md#rules)** — the SDK injects the ANcpLua.Analyzers version that `ANcpLuaAnalyzersVersion` in `src/Build/Common/Version.props` names; Renovate raises it when a new version is on nuget.org. Its README lists the rules of each release.
- **[Per-rule editorconfig profile](src/Config/Analyzer.ANcpLua.Analyzers.editorconfig)** — each AL rule on, with its fix, or off, with its reason, as that ANcpLua.Analyzers version ships them (3.2.0 and later); consumers override individual rules via the standard `dotnet_diagnostic.{ID}.severity = …` form.

## Related

- [ANcpLua.Analyzers](https://github.com/ANcpLua/ANcpLua.Analyzers) — Custom Roslyn analyzers (auto-injected)
- [ANcpLua.Roslyn.Utilities](https://github.com/ANcpLua/ANcpLua.Roslyn.Utilities) — Source generator utilities

---

*Initial architecture inspired by [Meziantou.NET.Sdk](https://github.com/meziantou/Meziantou.NET.Sdk).*
