# CLAUDE.md - src/

SDK source files: MSBuild props/targets and the shared rule set.

## Directory Structure

```
src/
  Sdk/                  # Sdk.props, Sdk.targets: the entry points a consumer's <Sdk Name="ANcpLua.NET.Sdk" /> imports
  Build/
    Common/             # Common.props: build and restore defaults, language conventions, CI detection
    Enforcement/        # Enforcement.props: the build checks (no project-SDK use, .NET SDK 11+, no VSTest under MTP)
    Package/            # ANcpLua.NET.Sdk.props: packed as build/ and buildTransitive/; fails a package reference (ANCPSDK004)
                        #   ANcpLua.NET.Sdk.NoPackage.cs: packed as contentFiles/cs/any/, the same message as an #error
                        #   for a reference that excludes the build assets (not compiled here: Compile Remove)
  Config/               # The shared rule set (docs/specs/shared-rule-set.md)
                        #   - Rules.props               (the entry: analyzer properties + every *.editorconfig here)
                        #   - Rider.editorconfig        (Rider's inspections: on with a fix, or off with a reason)
                        #   - Analyzer.*.editorconfig   (generated; NetAnalyzers is curated the same way)
                        #   - Global.editorconfig       (compiler diagnostics and the IDE rules decided by hand)
                        #   - Compiler.editorconfig     (generated: the other IDE rules)
                        #   - CodingStyle / NamingConvention
                        #   - BannedSymbols[.NewtonsoftJson].txt (RS0030), BannedApiAnalyzers.LICENSE.txt; the
                        #     analyzer itself is copied from its restored package into tools/BannedApiAnalyzers/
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
   `nami.mcp.esproj`, 2026-12-10). The exception is `Build/Package/ANcpLua.NET.Sdk.props`: NuGet imports
   it only for a package reference to the SDK, which is wrong in any project type, so its error has no guard.
2. **A project's own value wins**: a default has `Condition="'$(Property)' == ''"`.
3. **One package, no versions**: the SDK adds one package, ANcpLua.Ward (since 6.1, `Build/Common/Common.props`),
   and defines no version property. A consumer declares its other packages in its own `Directory.Packages.props`, where its update bot sees them.
   The one analyzer the rule set needs, Microsoft.CodeAnalysis.BannedApiAnalyzers, travels inside the SDK
   package (`tools/BannedApiAnalyzers/`, added as `Analyzer` items by `Config/Rules.props`), as the .NET
   analyzers travel inside Microsoft.NET.Sdk.
4. **One default for every consumer**: the build defaults, and the language conventions 6.0 introduces
   for every consumer (`LangVersion`, `Nullable`, `ImplicitUsings`, `GenerateDocumentationFile`, warnings
   as errors in CI and Release; the coordinator's call of 2026-12-11). They were not uniform before, so
   for some consumers they are new (the root `CLAUDE.md`, "Core defaults", says which). Global usings, `AllowUnsafeBlocks`,
   `RollForward`, `PackAsTool`, package metadata and container settings differ between repositories and
   stay in them.
5. **nuspec**: `<file>` entries are enumerated, not globbed (`Config/*` matched nothing on Windows pack
   agents in v3.3.0). A new file in `Config/` needs its line in `ANcpLua.NET.Sdk.nuspec`. The analyzer's
   files come from `$BannedApiAnalyzersDirectory$`, which `ANcpLua.NET.Sdk.csproj` sets in
   `NuspecProperties`; a `-p:NuspecProperties=…` on the command line replaces that list and fails the pack.
