# CLAUDE.md — ANcpLua.NET.Sdk

This file provides guidance to Claude Code (claude.ai/code) and other AI agents when
working with code in this repository. Per-directory
`CLAUDE.md` files also exist under `src/`, `tools/`, and `tests/` — read them when working
in those areas.

This is an **additional MSBuild SDK** (not an application) since 6.0 (2026-12-11): a consumer keeps
`Microsoft.NET.Sdk` or `Microsoft.NET.Sdk.Web` in every project and names this SDK once, with
`<Sdk Name="ANcpLua.NET.Sdk" />` in its root `Directory.Build.props`, the version pinned under
`msbuild-sdks` in `global.json`. The SDK sets project-neutral build and restore defaults and the
language conventions 6.0 introduces for every consumer, imports the shared rule set and runs its build
checks. It adds one package, ANcpLua.Ward (since 6.1, 2026-12-12; `<Ward>off</Ward>` turns it off), and
defines no version variables. The
"code" is mostly `.props`/`.editorconfig`.

## Framework conventions

Branch protection, auto-merge, release flow, and the cross-repo bootstrap rules for
the ANcpLua framework repos (ANcpLua.Roslyn.Utilities and this SDK; ANcpLua.Analyzers counts as archived since 2026-12-12, Ward replaced it) are
documented once at
[ANcpLua/renovate-config](https://github.com/ANcpLua/renovate-config#ancplua-framework-conventions--renovate-config).
This file documents conventions specific to *this* repo only.

## Packages produced

| Package                     | Purpose |
|-----------------------------|---------|
| `ANcpLua.NET.Sdk`           | The SDK: `Sdk/Sdk.props`, `Sdk/Sdk.targets`, `Build/`, `Config/` |
| `ANcpLua.NET.Sdk.Templates` | `dotnet new` templates in the 6.0 shape (not an MSBuild SDK) |

`ANcpLua.NET.Sdk.Web` and `ANcpLua.NET.Sdk.Test` ended with 5.1; nothing packs them since 6.0. The
package mode ended too: `build/` and `buildTransitive/ANcpLua.NET.Sdk.props`
(`src/Build/Package/ANcpLua.NET.Sdk.props`) now fail the build with ANCPSDK004, because a reference
would otherwise build without the rule set and without a word, and Renovate merges ANcpLua.* majors on
green CI (ANcpLua.Roslyn.Utilities pins the SDK under a Renovate comment).
`README.md` ("Moving to 6.0") lists what a consumer changes.

## How this repo builds itself (important)

This repo **does not build with its own SDK**: its projects would need the package before it exists.
They use plain `Microsoft.NET.Sdk` and *dogfood* the shared rule set: `Directory.Build.props` imports
`src/Config/Rules.props` (`EnableEditorConfigDogfooding`). Consequence: **`dotnet build` does not
exercise the SDK's import chain** — the test suite does, by packing the SDK and building throwaway
consumer projects against it (see Testing below).

## Build / test / pack commands

```bash
# Build the repo's own projects + the generator (dogfoods the rule set, uses Microsoft.NET.Sdk)
dotnet build ANcpLua.NET.Sdk.slnx

# Run the SDK behavior tests (xUnit v3 on Microsoft Testing Platform)
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj
#   Filter (MTP syntax — see tests/ANcpLua.Sdk.Tests/CLAUDE.md):
#     --filter-method "*EsProj*"     --filter-class "*RuleSetTests"

# Pack both NuGet packages to artifacts/
pwsh ./build.ps1 -Version <x.y.z>   # local pack only; CI computes the version (see "Releasing")
#   or a single package: dotnet pack src/ANcpLua.NET.Sdk.csproj -c Release -o artifacts

# Regenerate GENERATED files after changing their inputs (do not hand-edit the outputs):
dotnet run --project tools/ConfigFilesGenerator  # -> src/Config/Compiler.editorconfig, Analyzer.*.editorconfig
```

`global.json` pins .NET SDK `11.0.101` (rollForward `latestFeature`, prerelease allowed) and
sets the test runner to `Microsoft.Testing.Platform`. Its `sdk.version` also decides the
Microsoft.CodeAnalysis.NetAnalyzers version the generator reads and the .NET SDK the templates pin.

## Gate

Run before a push; CI runs the same checks in `nuget-publish.yml`, and `publish` needs both jobs:

```bash
dotnet tool restore
dotnet tool run ref -- warnings ANcpLua.NET.Sdk.slnx --gate -c Release   # CI: job `warnings`
dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj    # CI: job `test`
```

`ref warnings --gate` (RefTrace, pinned with jb in `.config/dotnet-tools.json`) builds the solution
and runs Rider's inspections on it, both under the shared rule set the repository dogfoods, and fails
on any warning or error of either engine. Fix each finding as a text edit; the spec says which rules
are on and why. No project file of this repository has a `NoWarn`, so `ref warnings` hides nothing.
On this Mac (2026-12-11, 6.0 branch) the `ref warnings` step took 19 to 47 s and the tests 25 s to
1 min 30 s for 52 to 56 tests, depending on what else ran.

## SDK import chain

```
global.json  msbuild-sdks: "ANcpLua.NET.Sdk": "<version>"
Directory.Build.props  <Sdk Name="ANcpLua.NET.Sdk" />
  top    → src/Sdk/Sdk.props
             ├─ Build/Common/Common.props        # build and restore defaults, language conventions, CI detection
             └─ Config/Rules.props               # the shared rule set
  bottom → src/Sdk/Sdk.targets
             └─ Build/Enforcement/Enforcement.props   # the build checks (targets)
```

MSBuild imports an `Sdk` element's `Sdk.props` at the top and its `Sdk.targets` at the bottom of the
file that holds it, so both run before the project file. An `Sdk` element takes no `Condition` and
reaches every project under that `Directory.Build.props`, also one that is not C#: nami's
`nami.mcp.esproj` failed its restore with NU1012 when a C# setting reached it (2026-12-10). So every
`PropertyGroup`, `ItemGroup` and target in these files has `'$(MSBuildProjectExtension)' == '.csproj'`;
`SdkTests.EsProj_*` checks that an `.esproj` evaluates as it does without the SDK.

## Core defaults

Set in `src/Build/Common/Common.props`, each with `Condition="'$(X)' == ''"`, so a project that sets the
property keeps its value (`SdkTests.Build_WhenTheProjectSetsADefault_KeepsItsOwnValue`). The first
seven are build and restore defaults; the rest are language conventions that 6.0 introduces as one
default for every consumer, on the coordinator's call of 2026-12-11, so no repository restates them.
They were not uniform before: the project-SDK consumers had them from 5.x, while none of nami, dotcov,
ancplua-fprog, ancplua-task-engine and csharp15 set `GenerateDocumentationFile`, and csharp15 and
ancplua-fprog's root set no `TreatWarningsAsErrors`; for those the conventions are new.

| Property | Value | Notes |
|----------|-------|-------|
| `RestoreEnableAnalyzerAssets` | `true` | `project.assets.json` lists each package's analyzers (5.1.25) |
| `RestoreUseStaticGraphEvaluation` | `true` | |
| `RestoreSerializeGlobalProperties` | `true` | |
| `Deterministic` | `true` | reproducible builds |
| `ContinuousIntegrationBuild` | `true` | when a build service's variable is set (`CI`, `GITHUB_ACTIONS`, `TF_BUILD` and others) |
| `Features` | `strict` | compiler checks that are off by default (CS7023) |
| `ReportAnalyzer` | `true` | |
| `LangVersion` | `latest` | also for `netstandard2.0` analyzers and generators, which would get C# 7.3 |
| `Nullable`, `ImplicitUsings` | `enable` | |
| `GenerateDocumentationFile` | `true` | the rule set turns CS1591, CS1573 and CS1712 off with keys, not a `NoWarn`; CS1570, CS1572 and the other XML-comment checks stay warnings |
| `TreatWarningsAsErrors`, `MSBuildTreatWarningsAsErrors` | `true` | when `ContinuousIntegrationBuild` is `true` or `-c Release` is passed |

`src/Config/Rules.props` sets `EnableNETAnalyzers`, `EnforceCodeStyleInBuild` (both `true`),
`AnalysisLevel` `latest` and `AnalysisMode` `None`. What differs between repositories stays in them:
`TargetFramework`, packages, global usings, `AllowUnsafeBlocks`, `RollForward`, `PackAsTool`, package
metadata, container settings.

`src/Build/Enforcement/Enforcement.props` fails the build of a `.csproj` that names the SDK as its
project SDK (ANCPSDK003, an initial target, so it comes before MSBuild reports the missing
Restore/Build/Pack target), on a .NET SDK older than 11.0.100, and on a `Microsoft.NET.Test.Sdk`
reference in a project with `UseMicrosoftTestingPlatform=true`. Both migration errors name README's
"Moving to 6.0".

## Shared rule set

`src/Config/Rules.props` and the global AnalyzerConfig files beside it decide what the compiler, the
.NET analyzers and Rider report as a warning. `docs/specs/shared-rule-set.md` has the curation, its
reasons and the measurements (2026-12-09); read it before changing a severity.

- A rule has two states: `warning` or `error` with a `# Fix:` line that names the text edit, or `none`
  with an `# Off:` line that names the reason. `RuleSetTests` fails on a line without one, on a key set
  in two files, and on a Rider inspection from `tests/ANcpLua.Sdk.Tests/RuleSet/jb-inspections.tsv`
  that `Rider.editorconfig` does not decide.
- Where the compiler or an SDK analyzer reports a concern, Rider's inspection for it is `none`: the
  build reaches every agent, CI run and language server, and jb reported 11 of the 19 analyzer rules
  the build reported on a probe (2026-12-09, jb 2026.3.1).
- `tools/ConfigFilesGenerator` writes a CA or IDE rule it sees for the first time as `none` with
  "Not curated yet". An analyzer package a consumer adds itself (ANcpLua.Ward, xunit.analyzers,
  AwesomeAssertions.Analyzers) keeps its authors' states: 5.x shipped a file per injected package, and
  each line equalled the package's default (checked 2026-12-11), so 6.0 dropped those files.
- After raising the pinned jb, refresh the inspection list (the spec's "Keeping the set current" has
  the command) and decide what `RuleSetTests` then names.

## First-party library references

The SDK installs `ANcpLua.Ward` in every `.csproj` since 6.1 (`src/Build/Common/Common.props`: a
`GlobalPackageReference` under central package management, a `PackageReference` otherwise). Renovate raises
the literal version on both items, and a Ward release then reaches each repository as the SDK line in its
`global.json`. A repository that referenced Ward itself drops that reference (NU1504 otherwise);
`<Ward>off</Ward>` keeps the package and runs no rule. Ward's own analyzer project is left out, because it packs
`ANcpLua.Ward` (NU1108). Ward depends on no first-party package and publishes on a tag, so a Ward release and
an SDK release cannot set each other off.

The SDK does **not** pin or inject `ANcpLua.Roslyn.Utilities`: consumers reference it like any other NuGet
package (`…Roslyn.Utilities.Sources` for `netstandard2.0` generators, `…Roslyn.Utilities` for `net10.0+`
runtime), and its releases and the SDK's ask nothing of each other.

## Versions

The repository's own projects (the generator, the tests) take their versions from literal
`PackageVersion` items in `Directory.Packages.props`, which Renovate's NuGet manager raises; the
Roslyn packages there move with `global.json`'s SDK band. The templates pin their packages in
`templates/*/Directory.Packages.props`. `renovate.json` keeps Renovate off `ANcpLua.NET.Sdk` itself.
Verify a version before writing it: `https://api.nuget.org/v3-flatcontainer/<lowercased-id>/index.json`.

## Repository layout

```
src/
  ANcpLua.NET.Sdk[.Templates].csproj / .nuspec   # the packaging projects
  Sdk/             # Sdk.props, Sdk.targets: the entry points (hand-written)
  Build/
    Common/        # Common.props: build and restore defaults, language conventions
    Enforcement/   # Enforcement.props: the build checks
    Package/       # ANcpLua.NET.Sdk.props: packed as build/ and buildTransitive/, fails a package reference
  Config/          # Rules.props (the shared rule set's entry), Rider.editorconfig, Global.editorconfig,
                   #   Compiler.editorconfig and Analyzer.*.editorconfig (GENERATED — see tools/),
                   #   CodingStyle / NamingConvention
tests/ANcpLua.Sdk.Tests/   # SDK behavior tests (pack SDK → build consumer projects → assert)
tools/             # ConfigFilesGenerator (standalone exe, net11.0, not packed)
templates/         # ancplua-app / ancplua-lib / ancplua-web (dotnet new sources)
```

### Testing architecture

Tests build *real* throwaway consumers against the packed SDK. `PackageFixture` packs the SDK once
per run; `SdkProjectBuilder.Create(fixture)` writes a `global.json` with the version under
`msbuild-sdks`, a `Directory.Build.props` with the `Sdk` element and a project on `Microsoft.NET.Sdk`
(`WithProjectSdk` for `.Web`, `AddJavaScriptProject` for an `.esproj`), and `BuildAsync()` builds it.

## Releasing

`.github/workflows/nuget-publish.yml` packs every push and pull request, tests the packages on
Linux, Windows and macOS, and publishes from `main`. It was rewritten on 2026-12-10; its file name
stays because nuget.org's trusted publishing policy names it.

- A push to `main` publishes when the diff since the last release touches anything outside `docs/`,
  `tests/`, `tools/`, `.github/`, `.config/` (the tool manifest), `renovate.json`, the root
  `NuGet.config` (the templates' own `nuget.config` files ship) and the agent instruction files. `README.md` ships as the packages' readme, so a README change publishes too. A
  push that changes nothing shipped ends green with the notice "Nothing to publish".
- The version is `VERSION` (MAJOR.MINOR) plus the number of commits since `VERSION` last changed:
  `echo "$(cat VERSION).$(git rev-list --count "$(git log -1 --format=%H -- VERSION)..HEAD")"`.
  Each commit has one version, so a re-run publishes the same version and nuget.org keeps what it
  already has. Raising `VERSION` ships the new minor or major with the same push.
- The run tags the commit it built as `vX.Y.Z` and creates a GitHub release whose notes come from
  the commits. Nothing reads a version from a tag, so a push needs no tag and no wait for a running
  publish: runs on `main` go one at a time, and a queued run that a newer push replaces ships with
  that newer run.
- Generated files follow their inputs without anyone running the generator. The pack job runs
  ConfigFilesGenerator and packs what it writes; when that differs from the commit (a new SDK in
  `global.json` brings new CA and IDE rules, for one), the tests read the regenerated files too, and on
  `main` the publish job commits them as github-actions[bot] and tags that commit. Pull after a
  dependency bump before editing `src/Config`. The generator takes a package version from
  `Directory.Packages.props` and NetAnalyzers' from `global.json`; a package that neither pins resolves
  to its newest version on nuget.org, prereleases included, so an upstream release alone can change
  generated files, and the next push then publishes and commits them.
- To see what a push shipped, read the run's notice ("Published X.Y.Z from …" or "Nothing to
  publish"; `gh run list --commit "$(git rev-parse <sha>)" --workflow nuget-publish.yml`; a short SHA matches no run, measured 2026-12-12), or `git tag --contains <sha>`
  for the first release that carries the commit. nuget.org's flat-container index lists a new version
  some minutes after the push (ANcpLua.NET.Sdk 5.1.1 was not listed ten minutes after, 2026-12-10). A
  cancelled run on `main` is one that a newer push replaced, not a failure.
- The run fails with the fix in its message when `VERSION` is below the highest release or when the
  version's tag belongs to another commit.
- The consumers are the ANcpLua repositories, so the SDK keeps no shims or backports for anyone
  else (2026-12-10). A change that takes something away raises the major in `VERSION` and gets a
  "Moving to N.0" section in `README.md`: what went, why and what to do instead, for the agent that
  updates a consumer later (6.0 has one; the older sections went with it, since every consumer was on
  5.1.19 or later on 2026-12-11). The repository keeps no CHANGELOG file; the GitHub releases list the
  commits of each version.
- nuspec `<file>` entries are enumerated, not globbed: `<file src="Config/*"/>` expanded to zero
  matches on Windows pack agents (v3.3.0 regression); see `src/*.nuspec`.
