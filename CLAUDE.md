# CLAUDE.md — ANcpLua.NET.Sdk

This file provides guidance to Claude Code (claude.ai/code) and other AI agents when
working with code in this repository. Per-directory
`CLAUDE.md` files also exist under `src/`, `tools/`, and `tests/` — read them when working
in those areas.

This is an **opinionated MSBuild SDK** (not an application): it ships standardized defaults,
policy enforcement, and analyzer injection that consuming `.csproj`s opt into with
`<Project Sdk="ANcpLua.NET.Sdk">`. The "code" is mostly `.props`/`.targets`/`.editorconfig`.

## Framework conventions

Branch protection, auto-merge, release flow, and the cross-repo bootstrap rules for
the three ANcpLua framework repos (ANcpLua.Roslyn.Utilities, this SDK, ANcpLua.Analyzers) are
documented once at
[ANcpLua/renovate-config](https://github.com/ANcpLua/renovate-config#ancplua-framework-conventions--renovate-config).
This file documents conventions specific to *this* repo only.

## Packages produced

| Package                  | Base SDK              | Purpose                                  |
|--------------------------|-----------------------|------------------------------------------|
| `ANcpLua.NET.Sdk`        | Microsoft.NET.Sdk     | Standard .NET libraries / apps           |
| `ANcpLua.NET.Sdk.Web`    | Microsoft.NET.Sdk.Web | ASP.NET Core web projects                |
| `ANcpLua.NET.Sdk.Test`   | Microsoft.NET.Sdk     | Test projects (xUnit v3 on MTP)          |
| `ANcpLua.NET.Sdk.Templates` | —                  | `dotnet new` templates (not an MSBuild SDK) |

The first three are consumed via `msbuild-sdks` in a consumer's `global.json`.

## How this repo builds itself (important)

This repo **does not build with its own SDK** — that would be a bootstrap cycle. The repo's
own projects use plain `Microsoft.NET.Sdk` and only *dogfood* the shipped editorconfigs:
`Directory.Build.props` imports `src/Config/Rules.props`, the shared rule set (see
`EnableEditorConfigDogfooding` and "Shared rule set" below). Consequence: **`dotnet build` does not exercise the SDK's
import chain** — the test suite does, by packing the SDK and building throwaway sample
projects against it (see Testing below).

## Build / test / pack commands

```bash
# Build the repo's own projects + tools (dogfoods editorconfigs, uses Microsoft.NET.Sdk)
dotnet build ANcpLua.NET.Sdk.slnx

# Run the SDK behavior tests (xUnit v3 on Microsoft Testing Platform)
dotnet test tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj
#   Filter (MTP syntax — see tests/ANcpLua.Sdk.Tests/CLAUDE.md):
#     --filter-method "*BannedApi*"     --filter-class "*MtpDetectionTests"

# Pack all 4 NuGet packages to artifacts/ (stamps the version into Version.props first)
pwsh ./build.ps1 -Version <x.y.z>   # local pack only; CI computes the version (see "Releasing")
#   build.ps1 writes that version into src/Build/Common/Version.props: `git checkout` the file after
#   or a single package: dotnet pack src/ANcpLua.NET.Sdk.csproj -c Release -o artifacts

# Regenerate GENERATED files after changing their inputs (do not hand-edit the outputs):
dotnet run --project tools/SdkGenerator          # -> src/Sdk/<variant>/Sdk.props|targets
dotnet run --project tools/ConfigFilesGenerator  # -> src/Config/Analyzer.*.editorconfig, BannedSymbols.*.txt
```

`global.json` pins .NET SDK `11.0.101` (rollForward `latestFeature`, prerelease allowed) and
sets the test runner to `Microsoft.Testing.Platform`.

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
On this Mac (2026-12-11) the `ref warnings` step took 22 to 42 s in three runs, one of them with an
empty jb cache, and the tests 2 min 13 s for 229 tests.

## SDK import chain

Per-variant entry points live in `src/Sdk/<variant>/{Sdk.props,Sdk.targets}` and are
**generated** by `tools/SdkGenerator` — they are intentionally minimal; all real logic lives
in `src/Build/`. `Sdk.props` wires the shared logic in via MSBuild's standard extension hooks
rather than direct imports:

```
src/Sdk/<variant>/Sdk.props
  ├─ sets CustomBeforeDirectoryBuildProps += Build/Common/Common.props
  ├─ sets BeforeMicrosoftNETSdkTargets    += Build/Common/Common.targets
  ├─ Import Build/Common/Version.props          # version constants (source of truth)
  ├─ Import Build/Common/GlobalPackages.props   # analyzer injection (GlobalPackageReference)
  ├─ Import Microsoft.NET.Sdk[.Web] Sdk.props   # base SDK
  ├─ Import Build/Enforcement/Enforcement.props # banned-package policy
  └─ Import Build/Enforcement/DeterminismAndSourceLink.props

Build/Common/Common.props   → imports ContinuousIntegrationBuild.props
Build/Common/Common.targets → imports, in order:
      SourceGenerators.targets
      Tests.targets               (only when IsTestProject == true)
      ../Enforcement/VersionEnforcement.targets   # ANCPSDK002: verifies Version.props was imported
```

The `Common.props`/`Common.targets` files run *because* the base Microsoft SDK honors the
`CustomBeforeDirectoryBuildProps` / `BeforeMicrosoftNETSdkTargets` hooks — they are not
imported directly by `Sdk.props`. (`Common.props` is imported directly only in the rarer
"inner SDK" case where the project already imports `Microsoft.NET.Sdk`.)

## Auto-detected properties

| Property                    | Detection logic |
|-----------------------------|-----------------|
| `IsTestProject`             | `ANcpLuaSdkName == ANcpLua.NET.Sdk.Test` (`Common.props`); otherwise the project sets it, or a test package such as Microsoft.NET.Test.Sdk does. The SDK reads no test project from a name. |
| `ANcpLuaSingleFileApp`      | `FileBasedProgram == true` (.NET 10+ `#:sdk` file-based program) |
| `_IsSourceGeneratorProject` | `IsRoslynComponent == true` or `IsSourceGenerator == true`; or the lowercased project name contains `analyzer` or `generator`, unless `IsTestProject == true` or the name ends in `.Tests`/`.Test` (a generator's tests read files, which `EnforceExtendedAnalyzerRules` forbids; seen in ErrorOrX and ANcpLua.Analyzers, 2026-12-10) |

## Core defaults

Set in `src/Build/Common/Common.props` (for consumers) and mirrored in `Directory.Build.props`
(for this repo's own dogfooding). All use `Condition="'$(X)' == ''"` so consumers can override.

| Property | Value | Notes |
|----------|-------|-------|
| `LangVersion` | `latest` | |
| `Nullable` | `enable` | |
| `ImplicitUsings` | `enable` | |
| `Deterministic` | `true` | reproducible builds |
| `EnableNETAnalyzers` | `true` | set by `src/Config/Rules.props`, as the next three |
| `AnalysisLevel` | `latest` | |
| `AnalysisMode` | `None` | a CA rule is on only where the rule set says so |
| `EnforceCodeStyleInBuild` | `true` | in every configuration, so a Debug build and CI report the same |
| `TreatWarningsAsErrors` | `true` | **only** in CI (`ContinuousIntegrationBuild`) or `Release` |
| `NuGetAudit` | `true`, mode `all`, level `low` | audit warnings become errors in CI/Release |
| `ManagePackageVersionsCentrally` | `true` | **CPM is mandatory** (see below) |
| `CentralPackageTransitivePinningEnabled` | `true` | |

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
- SDK consumers get the set through `Common.props`. A project on `Microsoft.NET.Sdk` gets it, and
  nothing else, through a `PackageReference` to `ANcpLua.NET.Sdk`
  (`src/Build/Package/ANcpLua.NET.Sdk.props`, packed as `build/ANcpLua.NET.Sdk.props`).
- `tools/ConfigFilesGenerator` writes a CA or IDE rule it sees for the first time as `none` with
  "Not curated yet". An analyzer package that ships its rules' states in
  `buildTransitive/editorconfig/Default.editorconfig` owns them (ANcpLua.Analyzers from 3.2.0): the
  generator copies each state with its `# Fix:` or `# Off:` line from the package version
  `Version.props` pins, writes a rule that file does not decide as `none`, and drops a rule the package
  no longer has. Change such a state in the package, not here. Other analyzer packages keep their
  authors' severities.
- After raising the pinned jb, refresh the inspection list (the spec's "Keeping the set current" has
  the command) and decide what `RuleSetTests` then names.

## Central Package Management is mandatory

Every consuming repo MUST ship a `Directory.Packages.props` (even an empty one with
`<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>`). Without it, restore
fails with `NU1015` because the SDK injects its analyzers as `GlobalPackageReference`, which
only resolves under CPM. This is the #1 consumer support issue.

## Analyzer injection & banned packages

Analyzers are injected as `GlobalPackageReference` (immutable under CPM) by
`GlobalPackages.props`. Injection is skipped for the analyzer's own package
(`PackageId == ANcpLua.Analyzers`) and has a non-CPM fallback branch.

| Injected analyzer | Scope |
|-------------------|-------|
| `ANcpLua.Analyzers` | all projects (the AL-rule set; counts drift — see that repo's `AnalyzerReleases.*.md`) |
| `Microsoft.CodeAnalysis.BannedApiAnalyzers` | all projects (`src/Config/BannedSymbols*.txt`) |
| `AwesomeAssertions.Analyzers` | test projects only |

Opt out entirely with `<DisableANcpLuaAnalyzers>true</DisableANcpLuaAnalyzers>`.

Banned packages (enforced in `Enforcement.props`): `PolySharp` (use
`ANcpLua.Roslyn.Utilities.Polyfills`), `FluentAssertions` (license — use `AwesomeAssertions`),
`Microsoft.NET.Test.Sdk` when MTP is enabled, and `DisableTransitiveProjectReferences`
(breaks CPM).

## Test project behavior

When `IsTestProject == true`, `Tests.targets` sets `OutputType=Exe`, injects `xunit.v3.mtp-v2`
+ `AwesomeAssertions` (+ its analyzer), adds global usings `Xunit` and `AwesomeAssertions`, and
configures TRX reporting. It **auto-detects** TUnit/NUnit/MSTest and sets `SkipXunitInjection`
so those frameworks coexist; you can also set `<SkipXunitInjection>true</SkipXunitInjection>`
manually.

## Source-generator Roslyn pin

Projects detected as source generators/analyzers get `Microsoft.CodeAnalysis.CSharp` pinned to
`SourceGeneratorRoslynVersion` (defaults to `$(RoslynVersion)` from `Version.props`) via
`VersionOverride`, keeping CPM intact. This implicit injection is fragile under IDE language
servers (Rider/Roslyn LSP/OmniSharp evaluating `Sdk.props` before `Common.props`); consumers
hitting that can set `<DisableImplicitRoslynPackageReference>true</DisableImplicitRoslynPackageReference>`
and declare the `PackageReference` explicitly. Override the version with
`<SourceGeneratorRoslynVersion>…</SourceGeneratorRoslynVersion>`.

## First-party library references

The SDK does **not** pin or auto-inject `ANcpLua.Roslyn.Utilities` or
`ANcpLua.Analyzers` as runtime deps for *consumers* — consumers reference them like any other
NuGet package (use `…Roslyn.Utilities.Sources` for `netstandard2.0` generators,
`…Roslyn.Utilities` for `net10.0+` runtime). Decoupled release cadence is intentional.

## Version.props: the source of truth

`src/Build/Common/Version.props` defines **all** package versions used across the SDK
ecosystem and is shipped *inside* the NuGet packages, flowing into every consumer. Notes:

- `ANcpSdkPackageVersion` is a `999.9.9` placeholder; `build.ps1` stamps the version CI
  computes at pack time (see "Releasing"), so a real version here would be overwritten.
- Versions carry inline comments explaining floors/pins (e.g. `YamlDotNet` floored by a
  transitive `Meziantou.Framework.DependencyScanning` constraint) — read them before bumping.

### Cross-repo awareness — was passiert, wenn du Versionen anfasst

Versionen fließen `Roslyn.Utilities → Analyzers → NET.Sdk → Consumer`: Analyzers bündelt
Roslyn.Utilities, das SDK injiziert Analyzers. Roslyn.Utilities und Analyzers bauen ihrerseits mit
einer veröffentlichten SDK-Version (ANcpLua.Agents ist seit 2026-12-10 archiviert). Ein Bump
dieser SDK-Version allein veröffentlicht dort nichts. Sonst liefe die Kette im Kreis, und jedes
SDK-Release zöge ein Roslyn.Utilities- und ein Analyzers-Release nach sich, ohne geänderten Code
(beobachtet 2026-12-10, behoben in Roslyn.Utilities `f2f6789` und Analyzers `6b6d79f`).
Truth-Source für Paket-Versionen ist **`src/Build/Common/Version.props`**, in die SDK-Packages
gepackt und in jedes Consumer-Projekt geladen. Ein lokales `Version.props` (sofern vorhanden)
wird *nach* der SDK-Datei importiert (last-wins) — um lokal AHEAD der publizierten SDK zu pinnen.

Bevor du eine Variable bumpst:

- **Truth fließt durch GlobalPackageReference.** Zeigt Truth auf eine Version, die noch nicht
  auf nuget.org liegt, scheitert *jeder* Restore mit `NU1102` — auch die SDK-eigenen Tests
  (sie packen ein Sample-Projekt und builden es). Renovate zieht eine Variable nach, über der
  `<!-- renovate: datasource=nuget depName=<Paket-Id> -->` steht (Custom Manager im Preset
  `ANcpLua/renovate-config`, seit 2026-12-10 dort): es sieht nur indizierte Versionen und merged
  Updates von `ANcpLua.*`, Majors eingeschlossen (seit Preset `2d901f8`), wenn die CI grün ist; ein
  Consumer, den ein Major bricht, bleibt rot. So läuft `Roslyn.Utilities → Analyzers → NET.Sdk → Consumer`
  ohne Handgriff (seit 2026-12-10; vorher las das Preset einen nackten Wert wie `3.0.1` mit
  `nuget`-Versioning als „≥ 3.0.1“ und schlug nie ein Update vor, Fix renovate-config `a9e36e4`).
  Hier tragen den Kommentar alle Pins mit einem festen Wert außer `DotNetSdkVersion`,
  `RoslynVersion` und `RoslynAnalyzersVersion`: die hebt ein Agent zusammen mit dem SDK-Band in
  `global.json` (der Kommentar über ihnen in `Version.props` sagt warum). Eine neue Variable bekommt
  den Kommentar.
- **Self-Reference zeigt auf last-PUBLISHED.** Eine Variable für das *eigene* Paket des Repos
  muss auf die zuletzt publizierte Version zeigen, nicht auf die hochkommende — beim Restore
  (vor Pack) existiert die neue Version noch nicht; CI stampt sie per `-p:Version=X.Y.Z`.
- **Bumps haben transitive Konsequenzen unter CPM.** Downgrade ist `NU1109` (Hard-Error). Wenn
  ein Bump nicht greift, steht der Grund in der Restore-Fehlermeldung — lesen.
- **Lokales Override gleich/unter Truth ist Müll** (Doppelpflege bzw. stille Regression) —
  prunen, sobald die SDK mit matching Werten publisht.
- **Alle drei Repos veröffentlichen gleich** (seit 2026-12-10): ein Push auf `main`, der etwas
  Ausgeliefertes ändert, wird veröffentlicht; `VERSION` hält MAJOR.MINOR, der Patch ist die Zahl
  der Commits seit der letzten Änderung von `VERSION`. Details unter „Releasing“.
- **Verifiziere Versionen vor dem Bump** via
  `https://api.nuget.org/v3-flatcontainer/<lowercased-id>/index.json`.

## Repository layout

```
src/
  ANcpLua.NET.Sdk[.Web|.Test|.Templates].csproj / .nuspec   # the packaging projects
  Build/
    Common/        # Version.props (truth), Common.props/.targets, GlobalPackages.props,
                   #   SourceGenerators.targets, Tests.targets, CI detection
    Enforcement/   # Enforcement.props (banned pkgs), Determinism…, VersionEnforcement.targets
  Config/          # FLAT since v3.3.0: Rules.props (the shared rule set's entry), Rider.editorconfig,
                   #   Analyzer.*.editorconfig, *.editorconfig style files, BannedSymbols*.txt,
                   #   default.runsettings   (Analyzer.* and Compiler are GENERATED — see tools/)
  Sdk/<variant>/   # GENERATED Sdk.props/Sdk.targets entry points (see tools/SdkGenerator)
tests/ANcpLua.Sdk.Tests/   # SDK behavior tests (pack SDK → build sample projects → assert)
tools/             # SdkGenerator, ConfigFilesGenerator (standalone exes, net11.0, not packed)
templates/         # ancplua-app / ancplua-lib / ancplua-web (dotnet new sources)
```

### Testing architecture

Tests build *real* throwaway projects against the packed SDK. `PackageFixture` packs the SDK
once per run; `SdkProjectBuilder.Create(fixture)` spins up an isolated project you configure
fluently and `BuildAsync()`. Tests parametrize over three import styles — `<Project Sdk="…">`,
`<Sdk Name="…"/>`, and SDK-in-`Directory.Build.props` — to prove all wiring paths work.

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
- Generated files follow their inputs without anyone running the generators. The pack job runs
  SdkGenerator and ConfigFilesGenerator and packs what they write; when that differs from the commit
  (a version bump in `Version.props` changes the help links in `Analyzer.ANcpLua.Analyzers.editorconfig`,
  for one), the tests read the regenerated files too, and on `main` the publish job commits them as
  github-actions[bot] and tags that commit. Pull after a dependency bump before editing `src/Config`.
  ConfigFilesGenerator resolves a package that `Version.props` does not pin to its newest version on
  nuget.org, prereleases included, so an upstream release alone can change generated files; the next
  push then publishes and commits them. `lint_config` did the same before 2026-12-10 and made no such
  commit in the 60 days before.
- To see what a push shipped, read the run's notice ("Published X.Y.Z from …" or "Nothing to
  publish"; `gh run list --commit <sha> --workflow nuget-publish.yml`), or `git tag --contains <sha>`
  for the first release that carries the commit. nuget.org's flat-container index lists a new version
  some minutes after the push (ANcpLua.NET.Sdk 5.1.1 was not listed ten minutes after, 2026-12-10). A
  cancelled run on `main` is one that a newer push replaced, not a failure.
- The run fails with the fix in its message when `VERSION` is below the highest release or when the
  version's tag belongs to another commit.
- The consumers are the ANcpLua repositories, so the SDK keeps no shims or backports for anyone
  else (2026-12-10). A change that takes something away raises the major in `VERSION` and gets a
  "Moving to N.0" section in `README.md`: what went, why and what to do instead, for the agent that
  updates a consumer later. The repository keeps no CHANGELOG file; the GitHub releases list the
  commits of each version.
- nuspec `<file>` entries are enumerated, not globbed: `<file src="Config/*"/>` expanded to zero
  matches on Windows pack agents (v3.3.0 regression); see `src/*.nuspec`.
