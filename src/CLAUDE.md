# CLAUDE.md - src/

SDK source files: MSBuild props/targets and the shared rule set.

## Directory Structure

```
src/
  Sdk/                  # Sdk.props, Sdk.targets: the entry points a consumer's <Sdk Name="ANcpLua.NET.Sdk" /> imports
  Build/
    Common/             # Common.props: build and restore defaults, language conventions, CI detection
    Enforcement/        # Enforcement.props: the two build checks (.NET SDK 11+, no VSTest under MTP)
  Config/               # The shared rule set (docs/specs/shared-rule-set.md)
                        #   - Rules.props               (the entry: analyzer properties + every *.editorconfig here)
                        #   - Rider.editorconfig        (Rider's inspections: on with a fix, or off with a reason)
                        #   - Analyzer.*.editorconfig   (generated; NetAnalyzers is curated the same way)
                        #   - Global.editorconfig       (compiler diagnostics and the IDE rules decided by hand)
                        #   - Compiler.editorconfig     (generated: the other IDE rules)
                        #   - CodingStyle / NamingConvention
```

## SDK entry points

`Sdk/Sdk.props` imports `Build/Common/Common.props` and `Config/Rules.props`; `Sdk/Sdk.targets` imports
`Build/Enforcement/Enforcement.props`. Both are hand-written since 6.0 (SdkGenerator wrote one pair per
SDK variant before). A consumer names the SDK in its root `Directory.Build.props`, so MSBuild imports
`Sdk.props` at the top of that file and `Sdk.targets` at its bottom, before the project file.

## Key Conventions

1. **C# only**: every `PropertyGroup`, `ItemGroup` and target has
   `Condition="'$(MSBuildProjectExtension)' == '.csproj'"`. The Sdk element takes no condition and
   reaches every project under `Directory.Build.props`, a JavaScript `.esproj` included (NU1012 on nami's
   `nami.mcp.esproj`, 2026-12-10).
2. **A project's own value wins**: a default has `Condition="'$(Property)' == ''"`.
3. **No packages, no versions**: the SDK adds no `PackageReference` and defines no version property. A
   consumer declares its packages in its own `Directory.Packages.props`, where its update bot sees them.
4. **What every repository shares**: a setting belongs here when it holds for every C# project of every
   ANcpLua repository (the build defaults; `LangVersion`, `Nullable`, `ImplicitUsings`,
   `GenerateDocumentationFile`, warnings as errors in CI and Release). Global usings, `AllowUnsafeBlocks`,
   `RollForward`, `PackAsTool`, package metadata and container settings differ between repositories and
   stay in them.
5. **nuspec**: `<file>` entries are enumerated, not globbed (`Config/*` matched nothing on Windows pack
   agents in v3.3.0). A new file in `Config/` needs its line in `ANcpLua.NET.Sdk.nuspec`.
