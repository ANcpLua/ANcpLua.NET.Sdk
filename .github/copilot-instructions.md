# Copilot PR-review instructions for ANcpLua.NET.Sdk

An additional MSBuild SDK shipping `.props`/`.targets`/`.editorconfig` (not binaries) as one NuGet
package, `ANcpLua.NET.Sdk`, plus `ANcpLua.NET.Sdk.Templates`. Since 6.0 a consumer keeps
`Microsoft.NET.Sdk` in its projects and names this SDK once with `<Sdk Name="ANcpLua.NET.Sdk" />` in
its root `Directory.Build.props`. This file scopes to PR review only.

## Flag

- A `PropertyGroup`, `ItemGroup` or target in `src/Sdk`, `src/Build` or `src/Config/Rules.props` without
  `'$(MSBuildProjectExtension)' == '.csproj'`. The Sdk element reaches every project under
  `Directory.Build.props`, a JavaScript `.esproj` included, and a C# setting broke such a restore (NU1012).
- A default without `Condition="'$(Property)' == ''"`: a project that sets the property keeps its value.
- A `PackageReference`, `GlobalPackageReference` or version property added to the shipped files beyond
  `ANcpLua.Ward` (the single analyzer package 6.1+ installs, turned off with `<Ward>off</Ward>`). A
  consumer declares all other packages in its own `Directory.Packages.props`.
- A setting that holds for one project type or one repository (`TargetFramework`, global usings,
  `AllowUnsafeBlocks`, `RollForward`, test frameworks, packaging metadata, containers) added to the SDK.
  The language conventions 6.0 sets for every consumer (`LangVersion`, `Nullable`, `ImplicitUsings`,
  `GenerateDocumentationFile`, warnings as errors in CI and Release) belong in `Common.props`.
- A change that lets a `PackageReference` to the SDK, or `Sdk="ANcpLua.NET.Sdk"` in a project file, build
  without an error: both left the rule set out silently once (ANCPSDK004, ANCPSDK003).
- A file added to `src/Config` or `src/Build` without its `<file>` line in `src/ANcpLua.NET.Sdk.nuspec`
  (entries are enumerated, not globbed).
- A rule in a curated rule-set file without its `# Fix:` or `# Off:` line, or a key set in two files.
- Hardcoded paths in `.props`/`.targets` — use `$(MSBuildThisFileDirectory)`.

## Do not flag

- The repository's own projects use `Microsoft.NET.Sdk` and import `src/Config/Rules.props` directly:
  they build the SDK, so they cannot use it.
- Test patterns: xUnit v3 with Microsoft Testing Platform (MTP). Do not suggest legacy xUnit v2 /
  `Microsoft.NET.Test.Sdk` patterns.
