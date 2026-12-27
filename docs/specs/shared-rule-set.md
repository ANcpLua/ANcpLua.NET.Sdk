---
type: spec
status: draft
date: "2026-12-10"
prd: "ANcpLua/RefTrace docs/prd/agent-diagnostics.md#requirements R8 (goals G2 and G3)"
---

# The shared rule set

For the agents that maintain the rule set in this repository and the agents that bring a repository
onto it: what the set turns on and off and why, which engine reports what, how a repository
includes it, and what was measured.

## Goal

A coding agent that fixes every warning the build and Rider report for a repository, and runs both
again, sees nothing new; and the repository gets that with one line, the ANcpLua.NET.Sdk `Sdk` element
in its `Directory.Build.props` (since 6.0, 2026-12-11; a package reference until 5.1).

Requested by the owner on 2026-12-09 (PRD goals G2 and G3, requirement R8).

Terms used below:

- **jb**: `jb inspectcode`, the command-line build of Rider's inspections (the .NET tool
  JetBrains.ReSharper.GlobalTools). `--swea` switches its solution-wide analysis on.
- **Warning, note**: jb's report has the levels error, warning and note; a note is one of Rider's
  suggestions or hints. In the build, only warnings and errors are printed.
- **Gate**: the check a repository runs before a push, such as `dotnet build` with warnings as errors.
- **`ref warnings`**: the RefTrace command the PRD plans, which runs the build and jb and joins
  their findings.
- **nami, ancplua-fprog**: two public repositories of the same owner, used here for measurements.

## Out of scope

- Running the two engines and joining what they report. That is `ref warnings` (PRD R1 to R5); this
  spec only decides what each engine reports.
- Fixing a repository's findings and switching its gate on (PRD R11): one repository at a time,
  after this set.
- Whether a warning fails a build. `TreatWarningsAsErrors` and `MSBuildTreatWarningsAsErrors` stay in each
  repository's own `Directory.Build.props` or gate (removed from the SDK defaults in 7.0).
- Rider's suggestions and hints. No gate counts them (PRD R3), so they keep Rider's defaults.
- Cosmetic rewrites: formatting, unused usings, redundant qualifiers and casts, `var`, braces. Rider's
  cleanup applies them without a diagnosis (PRD R7, `ref cleanup`); none of them is a warning here.
- The rules of analyzer packages that a repository adds itself (`xunit.analyzers`, `MSTest.Analyzers`,
  `AwesomeAssertions.Analyzers`, `Microsoft.CodeAnalysis.Analyzers`,
  `Microsoft.VisualStudio.Threading.Analyzers`), and of `ANcpLua.Ward` (which the SDK installs since 6.1;
  it replaced `ANcpLua.Analyzers`, archived 2026-12-15, and absorbed `ANcpLua.Fprog.Analyzers` in 1.0.0;
  SDK 7.0 pins 1.0.1). Their authors decide their states; historically `ANcpLua.Analyzers` from 3.2.0 gave each rule
  one of the two states of this set as its default (Q2). Until 5.1 the SDK shipped a file
  `Analyzer.<package>.editorconfig` for each package it injected, and each line of those files equalled
  the package's default (checked 2026-12-11 for ANcpLua.Analyzers 3.2.0, xunit.analyzers,
  AwesomeAssertions.Analyzers, Microsoft.CodeAnalysis.BannedApiAnalyzers and System.ClientModel), so 6.0,
  which injects no package, dropped them without a change of state. It also dropped the banned-API list
  (`BannedSymbols.txt`, 48 lines), which is a state of its own and not a package default. 6.2 brings the
  list back for every C# project with the analyzer inside the SDK package (`Config/Rules.props`), without the
  six `Math.Round`/`MathF.Round` lines that ANcpLua.Analyzers dropped as AL1314 and without the four clock
  lines (`DateTime.Now`, `UtcNow` and the `DateTimeOffset` pair), which Ward's WD3001 reports since 6.1
  outside test projects. So BannedApiAnalyzers is an analyzer the SDK brings, and its generated file keeps
  the authors' states.
- Unity and Unreal inspections, and languages other than C#.
- The second half of G2, the same findings on a laptop and in CI for one commit. The set removes the
  one cause it had here (code-style rules that ran only in CI and Release builds), but no
  repository's CI runs the set yet; PRD R11 measures it when a gate switches on.

## Today

What held before this change, and what the probes for it showed. Commits are of 2026-12-09.

- ANcpLua.NET.Sdk at `86f134a` set `AnalysisLevel` to `latest-all` and 246 of 327 CA rules to
  `warning` (`src/Config/Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig`), ran the
  code-style analyzers only in CI and Release builds (`EnforceCodeStyleInBuild` in
  `src/Build/Common/Common.props`), and configured nothing for Rider. A Debug build on a laptop
  and a CI build of one commit could report different findings.
- nami left this SDK on 2026-11-15 (its commit `8c74308`) and keeps its own `.editorconfig` and
  `.globalconfig`. At `2799417` its Debug build reported no warning and Rider
  (`./eng/inspect.sh --configuration Debug`, jb 2026.3.1) reported 156 warnings and
  593 notes, none of which its gate runs. The largest groups were cosmetic:
  `RedundantNameQualifier` 48 and `RedundantUsingDirective` 29.
- Probes with jb 2026.3.1 and .NET SDK 11.0.101 on a two-file solution, each with an empty jb cache:
  - jb reads `resharper_<inspection>_highlighting` keys from a global AnalyzerConfig file
    (`is_global = true`) that reaches the project through an `EditorConfigFiles` item, also when the
    file lies outside the repository. It honours `global_level` between two such files, and a
    repository's own `.editorconfig` overrides them, as in the compiler.
  - jb reports its own copy of a compiler warning as `CSharpWarnings::CS8602` and follows
    `dotnet_diagnostic.CS8602.severity`.
  - With 19 analyzer rules reported by the build, jb reported 11 of them. It did not report CA1852,
    IDE0044, IDE0059, IDE0060, IDE0062, IDE0066, IDE0251 and IDE1005. It did report IDE0005,
    which the build cannot report without `GenerateDocumentationFile`.
  - Both engines reported one line under two names for pairs such as IDE0052 and
    `NotAccessedField.Local`, CA1851 and `PossibleMultipleEnumeration`, CA2200 and
    `PossibleIntendedRethrow`.
  - jb's cache (`--caches-home`) kept analyzer results across a change of a global AnalyzerConfig
    file: after CA1822 went from `warning` to `error`, a file analysed earlier still showed
    `warning`. Two wrong conclusions in this work came from that before the probes emptied the
    cache for each run. `ref warnings` has to drop or key its cache when a rule file changes.
- IDE0079 (unnecessary suppression) did not report in a command-line build for an unused
  `#pragma warning disable`, at severity `warning`.

## Behaviour

### What the set is

`src/Config/Rules.props` is the entry. For a `.csproj` project it sets four properties and adds every
`src/Config/*.editorconfig` file as a global AnalyzerConfig file.

| Property | Value | Why |
| --- | --- | --- |
| `EnableNETAnalyzers` | `true` | the CA rules run |
| `EnforceCodeStyleInBuild` | `true` | the IDE rules run in every build and configuration, so a laptop and CI report the same |
| `AnalysisLevel` | `latest` | the rule versions of the installed SDK |
| `AnalysisMode` | `None` | a CA rule is on only where the set says so; a rule that a later SDK adds stays off until it is decided |

| File | Decides | Written by |
| --- | --- | --- |
| `Global.editorconfig` | compiler diagnostics the set changes, and 64 IDE rules | hand |
| `Compiler.editorconfig` | the other IDE rules of the SDK's code-style analyzers | `tools/ConfigFilesGenerator`, decisions by hand |
| `Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig` | 325 CA rules | the generator, decisions by hand |
| `Rider.editorconfig` | 341 Rider inspections | hand |
| `CodingStyle.editorconfig`, `NamingConvention.editorconfig` | style preferences that cleanup applies; they report nothing | hand |
| `Analyzer.Microsoft.CodeAnalysis.Analyzers.editorconfig` | the RS rules of the Roslyn SDK analyzers, at their defaults (out of scope above) | the generator |
| `Analyzer.Microsoft.CodeAnalysis.BannedApiAnalyzers.editorconfig` | RS0030, RS0031 and RS0035, at their defaults; `BannedSymbols*.txt` name the banned APIs | the generator |

A rule has two states. On is `warning` or `error` with a `# Fix:` line that names the text edit.
Off is `none` with an `# Off:` line that names the reason. There is no `suggestion`: a finding that
no gate fails on and no agent has to fix would be a second answer.

### Which engine owns what

One engine reports each concern. The build comes first, because every agent, CI run and language
server has it, and because jb reported only part of the analyzers' findings in the probe.

| Concern | Owner | The other engine |
| --- | --- | --- |
| Language rules: nullability, unreachable code, unused locals, obsolete members, exhaustive `switch` expressions | the compiler | Rider's copies, about 210 inspections (`CSharpWarnings::CS*`, `*.Compiler`), follow the same `dotnet_diagnostic.CS*` keys. A disagreement is a jb defect; `ref warnings` names the known ones. |
| Code style rules that are on (IDE) and code quality rules (CA) | the SDK's analyzers, in the build | Rider's inspection for the same concern is `none` (52 inspections, each naming its owner; for example `UnusedMember.Local`, whose owner is IDE0051). jb still passes on some analyzer findings under the analyzer's own id; that is the same finding, not a second rule. |
| Defects only Rider finds | Rider (`jb inspectcode`) | no analyzer reports them |
| Rules of an analyzer package | that package, in the build | Rider's inspection stays on where a repository without the package would otherwise lose the check; with the package both can report the same code, and one fix clears both (for example `CapturedPrimaryConstructorParameterIsMutable` and AL1000) |
| Vulnerable dependencies | NuGet audit (NU1901 to NU1904) | Rider's `VulnerableApi` is `none` |

Inside the build two pairs overlap, and one deletion clears both findings of a pair: an unused
private field is CS0169 and IDE0051, and a local that is assigned and never read is CS0219 and
IDE0059 (both seen in the probe).

Two places where Rider owns a concern although an analyzer exists, each with its reason in the file:
unconditional recursion (`FunctionRecursiveOnAllPaths` covers every function, CA2011 only property
accessors), and dead conditions (`ConditionIsAlwaysTrueOrFalse` and two more; CA1508's 17 findings
in eleven repositories were all wrong, see A8).

### The curation by family

A rule is on when it meets all of these, and off when it fails one. The reason codes are the ones the
`# Off:` lines spell out.

1. It reports a defect (a bug, a leak, a race, a lost exception, dead code that hides a mistake), or
   it moves code toward unions, exhaustive matching, immutability and static functions.
2. Its fix is an edit an agent writes as text, at the finding or at places the compiler then names
   (a removed parameter fails to compile at each call that still passes it).
3. The fix is right without knowing intent the code does not show.
4. A run limited to some files reports it the same way as a run of the solution.

**Compiler.** Default severities, with three changes in each direction.

| Rules | State | Reason |
| --- | --- | --- |
| CS8509, CS8655, CS8846 (a `switch` expression misses a value, a null, or a value behind `when`) | `error` | a case added to an enum, a union or a closed hierarchy fails every build at each `switch` that misses it; fix: add the arm |
| CS1591, CS1573, CS1712 (missing XML documentation) | `none` | convention; nothing is wrong with the code |
| every other compiler warning | compiler default | the compiler's own messages name the edit |

The SDK writes documentation files (`GenerateDocumentationFile`), so CS1591 and CS1573 reach every SDK
project. Until 2026-12-11 the SDK also put CS1591, CS1573 and CA1014 into each project's `NoWarn`, and
RSEXPERIMENTAL002 into that of a project with `UseInterceptors`. A `NoWarn` hides an id from both
engines and wins over a repository's own key, and RefTrace 0.18.0 listed them in the header of every
SDK project as hidden ids that no file of its repository names. The set's keys decide the first three
now (A10); the fourth needs no decision. Probes on SDK 11.0.101, 2026-12-11:

- CS1591 and CS1573: a project with `GenerateDocumentationFile` and an undocumented public type reported
  both without the set and neither with it; the set's `none` keys suffice.
- CA1014: a global key `warning` made the build report it, the set's `none` (and `AnalysisMode` `None`)
  kept it off, and a `NoWarn` hid it even next to the key `warning`.
- RSEXPERIMENTAL002 is the experimental-API id of Roslyn's interceptor API
  (`GetInterceptableLocation`). With Microsoft.CodeAnalysis.CSharp 4.12.0 a call to it was an error,
  and a global key `none` silenced it, so the compiler honours the key. With 5.12.0 the call reported
  nothing: the API is no longer experimental. The id needs neither a `NoWarn` nor a key, and the set has none for it. No
  ANcpLua repository set `UseInterceptors` (searched 2026-12-11).

**Code style analyzers (IDE), 13 on, 109 off** (plus `IDE0005_gen`, `EnableGenerateDocumentationFile`, and `RemoveUnnecessaryImportsFixable`, all `none`).

| Family | Rules | State | Reason |
| --- | --- | --- | --- |
| Dead code | IDE0051, IDE0052, IDE0059, IDE0060 | on | an unused member, value or parameter is a forgotten use or leftover code that every later reader pays for; fix: delete it |
| Stale suppressions | IDE0076, IDE0080, IDE0370 | on | a suppression that suppresses nothing hides the next real finding; fix: delete it |
| Immutability and static functions | IDE0044, IDE0062, IDE0250, IDE0251 | on | fix: add `readonly` or `static` |
| Expressions | IDE0066 | on | a `switch` statement is not checked for missing cases, the expression is; fix: rewrite it |
| Race on a delegate | IDE1005 | on | fix: `handler?.Invoke(...)` |
| Style preferences: `var`, braces, expression bodies, `new()`, collection expressions, pattern forms, namespace form, formatting | about 100 rules | off | cosmetic; cleanup applies them |
| Unused usings | IDE0005 | off | cosmetic, and the build reports it only with `GenerateDocumentationFile` |
| Naming | IDE1006 | off | its fix is a rename |
| Unnecessary suppression | IDE0079 | off | does not report in a build (see Today) |
| Rules with an owner elsewhere | IDE0035, IDE0043, IDE0280, IDE0010, IDE0072 | off | CS0162, CA2241, CA1507, and the compiler's exhaustiveness errors |

**Code quality analyzers (CA), 68 on, 257 off.**

| Family | Rules on | Reason |
| --- | --- | --- |
| Resource ownership | CA1001, CA1821, CA2000, CA2215 | leaks; fix: `using`, or dispose in `Dispose` |
| Culture and comparison | CA1304, CA1305, CA1309, CA1310, CA1311 | output and comparisons that change with the machine's culture; fix: pass `CultureInfo.InvariantCulture` or `StringComparison.Ordinal` |
| Tasks and cancellation | CA2008, CA2012, CA2016, CA2024, CA2247, CA2261 | lost work and lost cancellation |
| Wrong use of an API | CA1069, CA1070, CA1416 to CA1422 (not CA1419, CA1421), CA1806, CA1856, CA1857, CA2002, CA2009, CA2013 to CA2015, CA2018 to CA2022 (not CA2020), CA2200, CA2208, CA2214, CA2219, CA2241 to CA2248 (not CA2243, CA2247), CA2252, CA2255 to CA2267 (not CA2258, CA2261, CA2263) | each is a defect at run time; most are warnings in the .NET SDK's own defaults |
| Equality | CA1067 | `Equals(T)` and `Equals(object)` that disagree |
| Logging | CA2017, CA2023, CA2254 | a template that does not match its arguments, or that is built at run time |
| Dead code | CA1507, CA1851 | a stale name in a string; a sequence enumerated twice |
| Toward functional style | CA1822, CA1852 | `static` members and `sealed` types; fix: add the modifier |
| Messages | CA1041 | an `[Obsolete]` without a message names no replacement |
| Security with one right fix | CA3075, CA5359, CA5364, CA5397 | DTD processing, a certificate check that accepts everything, a hard-coded protocol version |

| Family off | Rules | Reason |
| --- | --- | --- |
| API design conventions | most of CA1000 to CA1070, CA2201 to CA2237 | conventions for published libraries; the reported code has no defect |
| Naming | CA1700 to CA1727 | a rename |
| Metrics | CA1501 to CA1509 | the fix is a redesign |
| Performance preferences | most of CA1802 to CA1877, CA2026 to CA2028 | no defect; a measured hot path decides better than a blanket rule |
| Equivalent rewrites | CA1510 to CA1514, CA2249 to CA2251, CA2263 | cosmetic |
| Reviews | CA2100, CA3001 to CA3012, most of CA5350 to CA5405 | they ask for a security review, which no text edit settles |
| Legacy API families | CA2300 to CA2362 | BinaryFormatter, DataSet and their kind, which .NET 9 and later no longer ship or mark obsolete |
| Depends on intent | CA1308, CA1812, CA1849, CA2007 | the right fix depends on what the code is for |
| Wrong in most findings | CA1508, CA2025, CA2213 | in eleven repositories 32 of their 33 findings had no right fix (A8) |

**Rider, 103 on, 238 off** (of the 341 C# inspections that jb 2026.3.2 reports as a warning or an
error by default, not counting its copies of compiler warnings).

| Family | Count | State | Reason |
| --- | --- | --- | --- |
| Defects only Rider finds: data-flow results (a condition that is always true, a pattern that never matches, unreachable code, integer ranges), lock order and double-checked locking, `using` misuse, wrong equality in records, iterator and async-iterator results that nobody reads, collections that are only written or only read, positional properties of records that nothing reads, suspicious casts, string sorting by the machine's culture | 103 | on | each has a fix line in `Rider.editorconfig` |
| Equivalent rewrites: `Redundant*`, empty declarations, `partial` with one part | 82 | off | cosmetic; cleanup applies them |
| Owned by the build | 52 | off | each names the compiler or analyzer rule that owns it |
| JetBrains.Annotations checks | 29 | off | they need attributes the set does not use; nullable reference types own nullness |
| `.Global` inspections | 15 | off | they need solution-wide analysis, so a run limited to some files cannot reproduce them, and a use through reflection or serialization looks like no use |
| Depends on intent | 12 | off | for example `ShortLivedHttpClient`, `CompareOfFloatsByEqualityOperator`, `FunctionNeverReturns` |
| Other frameworks: CQRS annotations, WCF, Web Forms, the ReSharper SDK | 11 | off | not targeted |
| Conventions | 10 | off | for example `CheckNamespace` |
| Naming and shadowing | 9 | off | the fix is a rename |
| Closures | 2 | off | `AccessToDisposedClosure` and `AccessToModifiedClosure` have no text fix where the capture is meant: on nami 12 of 12 and 3 of 3 findings were lambdas a test runs at once or flags it sets on purpose |
| The rest | 16 | off | signature changes, nullable annotations trusted at a boundary, performance preferences, XML documentation, and single cases named in the file |

### How a repository includes the set

Since 6.0 one way: the repository names ANcpLua.NET.Sdk in its root `Directory.Build.props` and pins
the version in `global.json`:

```xml
<Project>
  <Sdk Name="ANcpLua.NET.Sdk" />
</Project>
```

```json
"msbuild-sdks": { "ANcpLua.NET.Sdk": "7.0.0" }
```

MSBuild imports the SDK's `Sdk.props` at the top of that file; it imports the build defaults and
language conventions of `Build/Common/Common.props` and `Rules.props`. Both come before the project file, so a project can
still change what they set. The projects keep `Microsoft.NET.Sdk` or `Microsoft.NET.Sdk.Web`.

An `Sdk` element takes no condition and reaches every project under the file, not only the C# ones.
Until 5.1 a repository without the SDK referenced the package with a `GlobalPackageReference`, and on
nami (2026-12-10) the JavaScript project `nami.mcp.esproj` then failed its restore with
NU1012, "Platform version is not present for one or more target frameworks"
(learn.microsoft.com/nuget/reference/errors-and-warnings/nu1012), until the reference carried a
condition on `.esproj`. So every group in `Rules.props` and `Common.props` applies to `.csproj` projects
only, and `SdkTests.EsProj_UnderTheSameDirectoryBuildProps_GetsNoCSharpSettingAndRestores` checks that
an `.esproj` restores and evaluates as it does without the SDK.

Until 5.1 the set reached a repository two ways: as part of the SDK for projects on
`Sdk="ANcpLua.NET.Sdk"`, and alone through a package reference, whose `build/ANcpLua.NET.Sdk.props`
imported `Rules.props`. The second way gave a repository the set without the SDK's defaults and
injected packages; 6.0 keeps the first way and drops what made the second necessary. A package
reference to 6.0 would build without the set and without a word, so the package's
`build/ANcpLua.NET.Sdk.props` now fails the build with ANCPSDK004 and names the move
(`SdkTests.Build_WhenAProjectReferencesTheSdkAsAPackage_FailsAndNamesTheMove`).

What the repository then removes: keys in its own `.editorconfig` and `.globalconfig` that the set
decides the same way. What it keeps: its deviations.

A code-style option with a severity suffix, such as `csharp_style_prefer_switch_expression =
true:suggestion`, decides that rule's severity in a build over its `dotnet_diagnostic.<id>.severity`
key: probed on SDK 11.0.101 with IDE0066 (ANcpLua.Analyzers, 2026-12-10), the suffix
`suggestion` or `silent` silenced the rule even next to `severity = warning`. The set's own files use
no suffix. A repository keeps no suffixed option for a rule the set turns on, or it lowers that rule
without a visible key; the options of IDE0044, IDE0059, IDE0060, IDE0062, IDE0066, IDE0250, IDE0251
and IDE1005 are the ones to look for.

A repository whose gate treats warnings as errors takes the set and fixes what it reports in one
change: the first Release or CI build with the set fails on those findings until they are fixed
(for nami, the 32 of A8). PRD R11 orders it that way.

### How a repository deviates

In its own `.editorconfig`, under `[*.cs]`, with the reason in a comment, in either direction:

```ini
[*.cs]
# Structured logging is on a hot path here.
dotnet_diagnostic.CA1848.severity = warning
# One process, one client: a short-lived HttpClient is a defect in this service.
resharper_short_lived_http_client_highlighting = warning
# Generated parsers keep their switch statements.
dotnet_diagnostic.IDE0066.severity = none
```

That file overrides the set in the compiler and in jb (probe above; A6 shows `none` for the
compiler). An explicit key also wins over `AnalysisMode` `None`, the way the set's own `warning`
lines do. A deviation needs no `# Fix:` line; those are for the set's files. A repository's own
`.globalconfig` wins for compiler and analyzer keys when its `global_level` is above the level of the
set's file that holds the key: `Global.editorconfig` 50, `Compiler.editorconfig` 40,
`Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig` 11 (nami's is 100). For a Rider key it does
not: on 2026-12-11 a `.globalconfig` at `global_level` 1000, at the repository root or above it, left
jb 2026.3.1's answer unchanged (A8), so a Rider deviation goes in the `.editorconfig`.

### Keeping the set current

- A CA or IDE rule that a new SDK or analyzer version adds arrives as `none` with
  `# Off: Not curated yet`: `tools/ConfigFilesGenerator` writes it so, and `AnalysisMode` `None` is
  meant to keep it off before the generator has run (not observed yet: no SDK has added a rule since).
  Deciding it means replacing that line with a fix or a reason.
- A WD rule's state changes in Ward (`src/Ward.Cli/Catalog.cs`, which sets each rule's default), not
  here. A repository gets the states of the ANcpLua.Ward version that its SDK version installs
  (`src/Build/Common/Common.props`).
- After raising jb in `.config/dotnet-tools.json`, run `dotnet tool restore`, refresh the inspection list
  and run `dotnet test --project tests/ANcpLua.Sdk.Tests/ANcpLua.Sdk.Tests.csproj
  --filter-class "*RuleSetTests"`. A1's test names every inspection that the new jb reports as a
  warning or an error by default and that `Rider.editorconfig` does not decide. The `jq` filter keeps
  the id, the default level and the categories of each such inspection that has a `CSHARP.` category
  or none.

  ```sh
  dotnet jb inspectcode --dumpIssuesTypes --no-updates -o=issues.sarif
  jq -r '.runs[0].tool.driver.rules[]
    | [.id, (.defaultConfiguration.level // ""), ([.relationships[]?.target.id] | join(","))]
    | select(.[1] == "warning" or .[1] == "error")
    | select((.[2] | test("CSHARP\\.")) or .[2] == "") | @tsv' issues.sarif | LC_ALL=C sort
  ```

  The output replaces the rows of `tests/ANcpLua.Sdk.Tests/RuleSet/jb-inspections.tsv` below its
  two comment lines.
- A Rider key is `resharper_`, the inspection id in snake case, `_highlighting`. The conversion is
  `StringUtil.MakeUnderscoreCaseName` in jb's `JetBrains.Platform.Core.dll` (decompiled from jb
  2026.3.1); `RuleSetTests.RiderKey` repeats it. It was checked by effect for the inspections that
  nami, ancplua-fprog and the probes reported: with their keys at `none` they were gone (A4, A8). For
  the others the key is derived, not observed.

## Acceptance criteria

### A1

When jb reports a C# inspection as a warning or an error by default, then `Rider.editorconfig`
decides it.

**Proof:** `RuleSetTests.RiderFile_DecidesEveryInspectionThatWarnsByDefault` passes against the list
of jb 2026.3.2 (341 inspections decided).

### A2

When a rule of the set is on, then a `# Fix:` line above it names the text edit; when it is off, an
`# Off:` line names the reason. No rule has a third state.

**Proof:** `RuleSetTests.CuratedFiles_NameAFixForEachRuleThatIsOnAndAReasonForEachThatIsOff` passes
over `Rider.editorconfig`, `Global.editorconfig`, `Compiler.editorconfig` and
`Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig`. From 5.1.20 to 5.1.25 it also read
`Analyzer.ANcpLua.Analyzers.editorconfig`, which 6.0 dropped (Out of scope).

### A3

When two global files of `src/Config` are read together, then no key is set in both, so no answer
depends on `global_level`.

**Proof:** `RuleSetTests.GlobalFiles_SetEachKeyOnce` passes.

### A4

When a project on `Microsoft.NET.Sdk` is under a `Directory.Build.props` with the ANcpLua.NET.Sdk
`Sdk` element and is built in Debug without `CI`, then the build reports IDE0051 for an unused private
member as a warning, `AnalysisMode` is `None`, `GenerateDocumentationFile` is `true`, and
`TreatWarningsAsErrors` keeps Microsoft.NET.Sdk's `false`.

**Proof:** `RuleSetTests.SdkElement_OnMicrosoftNetSdk_AppliesTheRuleSetInADebugBuildWithoutCi` passes
(2026-12-11). With the published package 4.2.1 from nuget.org (2026-12-10), a project on
`Microsoft.NET.Sdk` that referenced the package, whose one file had an unused `using`, a redundant
qualifier, a redundant cast, a redundant `Math.Abs` and an unused private method, got one warning from
`dotnet build` and the same one from jb: IDE0051.

### A5

When a project on `Microsoft.NET.Sdk.Web` is under the same `Directory.Build.props`, then it gets the
same IDE0051 and the SDK's build defaults; and the code-style rules run in a Debug build.

**Proof:** `RuleSetTests.SdkElement_OnMicrosoftNetSdkWeb_AppliesTheDefaultsAndTheRuleSet` and
`SdkTests.Build_WhenRunInDebugWithLocalEditorConfig_EnforcesCodeStyle` pass.

### A6

When a repository's `.editorconfig` sets a rule of the set to `none`, then the build no longer
reports it; and a rule the set turns off (IDE1006) is not reported.

**Proof:** `RuleSetTests.RepositoryEditorConfig_OverridesTheRuleSet` passes.

### A7

When the list of a jb version contains an inspection that `Rider.editorconfig` does not decide, then
A1's test fails and names it.

**Proof:** with a row for an inspection named `ZzInspectionOfANewerJb` (warning, `CSHARP.CodeSmell`)
appended to `jb-inspections.tsv`, `RuleSetTests.RiderFile_DecidesEveryInspectionThatWarnsByDefault` failed with
`Expected missing to be empty ... but found at least one item {"ZzInspectionOfANewerJb"}`; without
the row it passes (both run on 2026-12-09).

### A8

When nami includes the set, every finding is fixed by a text edit and both engines run again, then
no warning is left and nothing is new (PRD G2).

**Proof:** measured on 2026-12-09 in a worktree of nami at `2799417`, Debug, .NET SDK 11.0.101, jb
2026.3.1, each run as `./eng/inspect.sh --configuration Debug` with an empty jb cache. The set came
in through one line at the end of nami's `Directory.Build.props` that imports `Rules.props` from this
repository's checkout, which is where the package's `build` file imports it; nami's own
`.editorconfig` and `.globalconfig` stayed as they are.

| Run | Build warnings | Rider warnings | Rider notes |
| --- | --- | --- | --- |
| Before, nami's own rules | 0 | 156 | 593 |
| With the set | 39 | 28, of which 26 repeat a build finding under the same analyzer id | 574 |
| After the fixes and three rules turned off | 0 | 0 | 573 |

Before, by rule: `RedundantNameQualifier` 48, `RedundantUsingDirective` 29, `AccessToDisposedClosure`
12, `InvalidXmlDocComment` 10, `RedundantCast` 8, `RedundantSuppressNullableWarningExpression` 8,
`NotAccessedPositionalProperty.Global` 6, `MemberHidesStaticFromOuterClass` 4,
`RedundantArgumentDefaultValue` 4, `RedundantExplicitArrayCreation` 4, `ShortLivedHttpClient` 4,
`AccessToModifiedClosure` 3, `CheckNamespace` 3, `UnusedMember.Local` 3, `RedundantNullableDirective`
2, `UnusedParameter.Local` 2, `UsingStatementResourceInitialization` 2, `LocalFunctionHidesMethod` 1,
`ParameterOnlyUsedForPreconditionCheck.Local` 1, `RedundantAssignment` 1,
`RedundantLambdaParameterType` 1.

With the set, 41 findings: IDE0370 16, IDE0062 6, CA2025 4, CA2213 4, IDE0251 3, IDE0051 2, IDE0060
2, CA1508 1, IDE0066 1 from the build, and `UsingStatementResourceInitialization` 2 from Rider alone.

Three rules were on in that run, CA1508, CA2025 and CA2213, and are off since. Their evidence, and
that of `NotAccessedPositionalProperty.Local`, is the measurement of 2026-12-11; a rerun replaces it.
In a worktree of each of eleven repositories (nami, ancplua-fprog, ANcpLua.Roslyn.Utilities, ErrorOrX,
ANcpLua.Analyzers, Paperless, dotcov, ancplua-task-engine, csharp15, ANcpLua.NET.Sdk, and RefTrace,
which takes no rule set and got the four keys alone), a `[*.cs]` section appended to the root
`.editorconfig` set the four keys to `warning`, and `ref warnings -c Release --json` (RefTrace 0.19.0,
jb 2026.3.1) listed the findings. The same keys in a `.globalconfig` with `global_level` 1000 did not
change jb's answer for the Rider key.

| Rule | Findings | With a right fix | State |
| --- | --- | --- | --- |
| CA1508 | nami 1, ancplua-fprog 16 | 0 | off |
| CA2025 | nami 4, dotcov 2, RefTrace 4 | 0 | off |
| CA2213 | nami 4, dotcov 2 | 1 | off |
| `NotAccessedPositionalProperty.Local` | ErrorOrX 7 | 6 | on |

The other six repositories reported none of the four; each rule's line in its file names the cases.
In ErrorOrX's worktree the six deletions compiled, the 315 tests of ErrorOrX.Tests passed, and a
second run reported only the seventh finding: `Person.Name` in `ErrorOr.EqualityTests`, whose tests
tell two records apart by it.

In the nami run of 2026-12-09 the other 32 findings were all fixed by text edits: 16 `!` deleted,
`static` added to 6 local functions, `readonly` to 3 struct members, 2 unused members deleted, 2
parameters of a method that gRPC calls by reflection renamed to `_` and `_1`, 1 `switch` statement
rewritten as an expression, and 2 object initializers on a `using` declaration turned into
assignments. The second run reported no warning from either engine and no note that the first had not
reported; the 16 deleted `!` produced no nullable warning.

What nobody reports under the set although Rider did before, 4 of the 156, because the analyzer
that owns the concern is narrower than Rider's inspection: an unused private method of a
`partial` class (IDE0051 misses it), two unused lambda parameters (IDE0060 looks at methods), and an
initial `= null` that every path overwrites (IDE0059 skips default-value initializers). Of the
other 152, 140 belong to inspections the set turns off, and 12 are still reported: 8 by IDE0370, 2 by
IDE0051 and 2 by Rider's `UsingStatementResourceInitialization`.

The edits compile; nami's tests were not run on them, because the worktree was removed after the
check and PRD R11 makes the real fixes.

### A9

When a second repository includes the set, a sample of its findings is fixed and both engines run
again, then the fixed findings are gone, the others are unchanged and nothing is new.

**Proof:** measured on 2026-12-09 in a worktree of ancplua-fprog at `fbcbecb`, Debug, with
`dotnet build` and `jb inspectcode --swea` (jb 2026.3.1, personal and global settings layers off,
empty cache). The set came in through a `Directory.Build.props` with the same one import.

| Run | Build warnings | Rider warnings | Rider notes |
| --- | --- | --- | --- |
| Before, Rider's defaults | 0 | 0 | 371 |
| With the set | 34: CA1305 25, IDE0066 8, CA1822 1 | 26, all of them the build's CA1305 and CA1822 findings | 352 |
| After 27 fixes | 7: IDE0066 7 | 0 | 350 |

Fixed: the 25 CA1305 findings (`CultureInfo.InvariantCulture` passed to `StringBuilder.AppendLine`
and `Diagnostic.GetMessage`), the CA1822 finding (`static` added) and one IDE0066 finding. The seven
IDE0066 findings that were left came back unchanged, and no warning or note was new. CA1305 also
reports an interpolated string whose holes are all strings, where the fix changes nothing: at least
10 of the 22 `AppendLine` findings were of that kind. The other 12 format a number into generated
C# source.

### A10

When a project uses the SDK, which writes documentation files, then the build reports none of CS1591,
CS1573 and CA1014 for code that has all three; and when the repository's own `.globalconfig` sets the three to `warning`, the
build reports all three, because no `NoWarn` of the SDK wins over the key.

**Proof:** `RuleSetTests.Sdk_TurnsTheDocumentationWarningsOffThroughTheSet` and
`RuleSetTests.RepositoryGlobalConfig_TurnsTheDocumentationWarningsOn` pass; with the SDK's former
`NoWarn` in `Common.props`, the second failed (2026-12-11). The probes under "The curation by
family", Compiler, measured each id.

## Open questions

- **Q1** Does Rider's editor read the `resharper_*` keys from a global AnalyzerConfig file the way
  `jb inspectcode` does? Unverified: the probes ran jb, which shares Rider's engine. Opening nami in
  Rider with the set and looking for a `RedundantNameQualifier` highlight settles it. If it does
  not, the Rider part also has to reach the repository's own `.editorconfig`.
- **Q2** Do the analyzer packages get the same treatment, a fix line or a reason for each rule?
  Decided for ANcpLua.Analyzers on 2026-12-10: yes, and the package owns the states. Its 3.2.0
  (commit `d7b58e2`, 2026-12-11) puts 39 rules on and 46 off and ships them in
  `buildTransitive/editorconfig/Default.editorconfig`. Against the SDK's file for 3.1.0, AL1700 went
  from `suggestion` to `warning`, 13 rules from `warning` to `none` and 33 from `suggestion` to `none`.
  Its rules' defaults carry the same states (each line of the SDK's copy equalled its rule's default,
  checked 2026-12-11), so since 6.0 the package's defaults decide and `src/Config` has no file for it,
  as for ANcpLua.Fprog.Analyzers (absorbed into ANcpLua.Ward 1.0.1 in SDK 7.0).
