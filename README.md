[![NuGet](https://img.shields.io/nuget/v/ANcpLua.NET.Sdk?label=NuGet&color=0891B2)](https://www.nuget.org/packages/ANcpLua.NET.Sdk/)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-7C3AED)](https://dotnet.microsoft.com/download/dotnet/11.0)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE.txt)

# ANcpLua.NET.Sdk

An additional MSBuild SDK for C# projects: build and restore defaults, the language conventions of
the ANcpLua repositories, the shared rule set for the compiler, the .NET analyzers and Rider with a list
of banned APIs, and the build checks. Every project keeps `Microsoft.NET.Sdk`
or `Microsoft.NET.Sdk.Web`; a repository names ANcpLua.NET.Sdk once, in its root
`Directory.Build.props`. The SDK adds one package to every C# project, [Ward](https://github.com/ANcpLua/Ward)
(`ANcpLua.Ward`, rules for mistakes coding agents make; since 6.1), and defines no version variables.
`<Ward>off</Ward>` in `Directory.Build.props` or a project keeps it installed and runs none of its rules. A
repository that referenced `ANcpLua.Ward` itself removes that reference when it moves to 6.1 (NU1504 otherwise).

## Quick start

`global.json` pins the version:

```json
{
  "sdk": {
    "version": "11.0.101",
    "rollForward": "patch"
  },
  "msbuild-sdks": {
    "ANcpLua.NET.Sdk": "7.0.0"
  }
}
```

`Directory.Build.props` at the repository root names the SDK:

```xml
<Project>
  <Sdk Name="ANcpLua.NET.Sdk" />
</Project>
```

The projects stay on Microsoft's SDKs:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
```

MSBuild imports the SDK's `Sdk.props` at the top of `Directory.Build.props` and its `Sdk.targets` at
the bottom, so a project file and the rest of `Directory.Build.props` come after it and can change
what it sets. The element belongs in `Directory.Build.props`, not in a project file: an element in both
places gives MSB4011 (imported twice), and a repository-wide `Directory.Build.props` applies once to every
project. An `Sdk` element takes no condition, so it also reaches projects that are not C#, such as
a JavaScript `.esproj`; everything below applies to `.csproj` projects only, and an `.esproj` evaluates
as it would without the SDK.

| Set by the SDK | Value | Why |
| --- | --- | --- |
| `RestoreEnableAnalyzerAssets` | `true` | `project.assets.json` lists the analyzers each package brings |
| `RestoreSerializeGlobalProperties` | `true` | |
| `Deterministic` | `true` | reproducible builds |
| `ContinuousIntegrationBuild` | `true` on a build service, below | |
| `Features` | `strict` | compiler checks that are off by default, such as CS7023 |
| `ReportAnalyzer` | `true` | analyzer timings in the binary log |
| `LangVersion` | `latest` | also in `netstandard2.0` projects, which would otherwise compile as C# 7.3 |
| `Nullable`, `ImplicitUsings` | `enable` | |
| `GenerateDocumentationFile` | `true` | the rule set turns the documentation warnings off |
| `EnableNETAnalyzers`, `EnforceCodeStyleInBuild` | `true` | the rule set, below |
| `AnalysisLevel`, `AnalysisMode` | `latest`, `None` | the rule set, below |

Each property above the rule set's applies only while it is empty, so a project or the rest of
`Directory.Build.props` can set its own value. The rule set's four apply always; a project file comes
after them and can still change them.

A build counts as CI when one of these variables is set. `CI`, `GITHUB_ACTIONS`, `TF_BUILD`, `APPVEYOR`,
`GITLAB_CI`, `TRAVIS`, `CIRCLECI`, `BUILDKITE` and `DRONE` count with any value but `0`, `false`, `no` and
`off`, so `CI=1` counts. `JENKINS_URL`, `BITBUCKET_BUILD_NUMBER`, `CODEBUILD_BUILD_ID`, `TEAMCITY_VERSION`
and `JB_SPACE_API_URL` count when set, and `BUILD_ID` with `BUILD_URL` or `PROJECT_ID`. A change of CI or
compiler warning-as-error mode compiles again, so setting `-p:TreatWarningsAsErrors=true` (or running in a repo that
turns it on in CI) after a local Debug build does not skip `CoreCompile`.

The build stops with a `POLICY:` error on a .NET SDK older than 11.0.100 and on a `Microsoft.NET.Test.Sdk` reference in a project with
`UseMicrosoftTestingPlatform` set to `true`.

The `ANcpLua.NET.Sdk.Templates` package scaffolds a solution in this shape:
`dotnet new install ANcpLua.NET.Sdk.Templates`, then `dotnet new ancplua-app`, `ancplua-lib` or
`ancplua-web`.

## The rule set

`src/Config/Rules.props` and the `.editorconfig` files beside it decide what the compiler, the .NET
analyzers and Rider (`jb inspectcode`) report as a warning. A rule is on, with the text edit that
fixes it named above it, or off, with the reason; the set has no suggestions. Rules that catch
defects or move code toward exhaustive matching, immutability and static functions are on; naming,
formatting, API-design conventions and other cosmetic or house-style rules are off. Where the build
reports a concern, Rider's inspection for it is off. [docs/specs/shared-rule-set.md](docs/specs/shared-rule-set.md)
has the curation and the measurements.

An analyzer package a repository adds itself, such as xunit.analyzers or
AwesomeAssertions.Analyzers, keeps the states its authors gave its rules. To deviate from the set, set
the rule in the repository's own `.editorconfig` under `[*.cs]`; it overrides the set in the build and
in Rider.

RS0030 reports a call to a banned API: local file times, `StringComparison.InvariantCulture`,
`Enum.TryParse` without `ignoreCase`, `new CultureInfo(string)`, `System.Tuple` and the `Newtonsoft`
namespaces; the clock is Ward's (WD3001, outside test projects). Each line of
`Config/BannedSymbols.txt` names the replacement; `Config/BannedSymbols.NewtonsoftJson.txt` covers the
`Newtonsoft` namespaces and its header comment names `System.Text.Json`. The package
ships Microsoft.CodeAnalysis.BannedApiAnalyzers beside them, so no package reference is needed; a project that
references that package itself keeps its version, and the SDK's copy steps aside.

## Moving to 7.0

7.0 stops turning warnings into errors by default and upgrades `ANcpLua.Ward` to `1.0.1` (which absorbs
`ANcpLua.Fprog.Analyzers`).

- **`TreatWarningsAsErrors` and `MSBuildTreatWarningsAsErrors` removed from `Common.props`.** Through 6.2 the
  SDK set both properties to `true` in CI and in `-c Release`, which forced every consumer that wanted warnings
  as warnings to write `<TreatWarningsAsErrors>false</TreatWarningsAsErrors>` (and
  `<MSBuildTreatWarningsAsErrors>false</MSBuildTreatWarningsAsErrors>`). Strict repositories now opt in
  directly in their own `Directory.Build.props` (or pass `-p:TreatWarningsAsErrors=true` and, for MSBuild
  task/target warnings, `-p:MSBuildTreatWarningsAsErrors=true` in their gate); `CoreCompileCache` still
  tracks `TreatWarningsAsErrors` (along with `ContinuousIntegrationBuild`, `WarningsAsErrors`,
  `WarningsNotAsErrors`, and `NoWarn`) so toggling compiler warnings-as-errors after a Debug build recompiles.
- **`ANcpLua.Ward` `1.0.1`.** Replaces `ANcpLua.Fprog.Analyzers`: drop any `ANcpLua.Fprog.Analyzers` reference,
  replace `[Fprog.FunctionalCore]` with `[Ward.FunctionalCore]` (generated by `WardAttributesGenerator`), replace
  `FPROG_TYPES` with `<WardTypes>true</WardTypes>` in the single owning domain `.csproj`, rename `fprog_pure_apis`
  to `ward_pure_apis`, and replace `FP0901` suppression guards (e.g. `git grep` checks for `SuppressMessage` /
  `#pragma warning disable`) with `WD8901`.

## Moving to 6.0

Until 5.1 the SDK lived two ways. Three repositories used it as their projects' SDK
(`Sdk="ANcpLua.NET.Sdk[.Web|.Test]"`) and got defaults, injected packages and the version variables
of `Version.props`; six referenced it as a package and got the rule set only, so a default such as
`RestoreEnableAnalyzerAssets` (5.1.25) never reached them. Packages the SDK injected did not appear in
a repository's own files, so `ref outdated` and the update bots did not see them. 6.0 has one model,
the one in "Quick start", and moves everything that is not a project-neutral default into the
repository that relies on it.

Gone in 6.0: the packages `ANcpLua.NET.Sdk.Web` and `ANcpLua.NET.Sdk.Test`; the package mode (a
`PackageReference` or `GlobalPackageReference` to the SDK now fails the build with ANCPSDK004 instead
of bringing the rule set);
`Build/Common/Version.props` and its variables; every injected package (ANcpLua.Analyzers,
Microsoft.CodeAnalysis.BannedApiAnalyzers with `BannedSymbols.txt`, which 6.2 brings back inside the SDK,
Microsoft.Sbom.Targets,
AwesomeAssertions and its analyzers, xunit.v3.mtp-v2, the Microsoft.Testing.Extensions packages,
GitHubActionsTestLogger, Microsoft.CodeAnalysis.CSharp for analyzer and generator projects); and the
settings listed in step 4. The checks for PolySharp, FluentAssertions,
`DisableTransitiveProjectReferences` and central package management are gone too.

1. **global.json.** Under `msbuild-sdks`, keep one entry, `"ANcpLua.NET.Sdk": "6.0.0"`, and remove
   `ANcpLua.NET.Sdk.Web` and `ANcpLua.NET.Sdk.Test`. A repository that referenced the SDK as a package
   adds the entry. Anything that reads those entries (a script, a `Version.props` regex) follows.
2. **Directory.Build.props.** Put `<Sdk Name="ANcpLua.NET.Sdk" />` first in the root file, and create
   the file if there is none. Remove a `PackageReference` or `GlobalPackageReference` to
   `ANcpLua.NET.Sdk` and the `.esproj` condition it carried: on 6.0 the reference fails the build with
   ANCPSDK004, because it would otherwise build without the rule set and without a word (a
   `Version.props` pin under a Renovate comment moves to 6.0 on its own). A nested `Directory.Build.props` that
   does not import the root one does not get the SDK; import the parent or repeat the element there.
3. **Project files.** `Sdk="ANcpLua.NET.Sdk"` becomes `Sdk="Microsoft.NET.Sdk"`, `ANcpLua.NET.Sdk.Web`
   becomes `Microsoft.NET.Sdk.Web`, and `ANcpLua.NET.Sdk.Test` becomes `Microsoft.NET.Sdk` with
   `<OutputType>Exe</OutputType>`, `<IsTestProject>true</IsTestProject>`, `<IsPackable>false</IsPackable>`
   and `<UseMicrosoftTestingPlatform>true</UseMicrosoftTestingPlatform>`. 5.x's test targets set the last
   one, and nothing else does; the SDK's check against `Microsoft.NET.Test.Sdk` applies only where it is
   `true`. A project that still names `ANcpLua.NET.Sdk` as its SDK
   fails with ANCPSDK003, which names this section.
4. **Settings 5.x made that 6.0 leaves to the repository.** 6.0 still set `LangVersion`,
   `Nullable`, `ImplicitUsings`, `GenerateDocumentationFile` and (through 6.2; removed in 7.0) warnings as errors in CI and Release.
   Add to the root `Directory.Build.props`, after the `Sdk` element, only what the repository relied on
   of the rest; the global usings were the common case:

   ```xml
   <ItemGroup Condition="'$(MSBuildProjectExtension)' == '.csproj'">
     <Using Include="System.Diagnostics.CodeAnalysis" />
     <Using Include="System.Globalization" />
     <Using Include="System.Text" />
   </ItemGroup>
   ```

   5.x also set, and 6.0 no longer sets: `AllowUnsafeBlocks`; `TargetFramework` `net11.0` for a
   project that named none (name it in the project); `ManagePackageVersionsCentrally` and
   `CentralPackageTransitivePinningEnabled` (put them in `Directory.Packages.props`); `NuGetAudit` with
   mode `all` and level `low`, and `NU1900` to `NU1904` as errors in CI and Release (through 6.2, warnings as
   errors covered them unless a project turned that off; since 7.0, only where the repository enables
   `TreatWarningsAsErrors`); `RollForward` `LatestMajor` and `PackAsTool` for
   executables; `EnforceExtendedAnalyzerRules` for projects named `*Analyzer*` or `*Generator*`; and for
   packages `DebugType`, `IncludeSymbols` with `snupkg`, `EmbedAllSources`, `EmbedUntrackedSources`,
   `PublishRepositoryUrl`, `EnablePackageValidation`, the README and LICENSE files, `Authors`, `Company`
   and `PackageLicenseExpression` for projects named `ANcpLua*`, an SBOM in CI, and on GitHub Actions a
   version from the tag or `-build-<sha>` and the container registry settings of web projects.
5. **Directory.Packages.props.** A `$(…Version)` variable that came from the SDK's `Version.props` is
   empty now; write the version instead. The values in 5.1.28, the last 5.x release, were `RoslynVersion` and
   `RoslynAnalyzersVersion` 5.12.0, `DotNetRuntimeVersion` and `MicrosoftExtensionsVersion` 11.0.1,
   `AwesomeAssertionsVersion` 9.6.0, `AwesomeAssertionsAnalyzersVersion` 9.0.8, `XunitV3Version` 4.0.4,
   `MTPExtensionsVersion` 2.5.3, `GitHubActionsLoggerMTPVersion` 3.0.6, `ANcpLuaAnalyzersVersion` 3.2.0,
   `BasicReferenceAssembliesVersion` 1.8.15, `BannedApiAnalyzersVersion` 5.6.0, `SbomTargetsVersion`
   4.1.13 and `NuGetVersion` 8.0.1. Then declare the packages the SDK injected, where they were used:

   ```xml
   <ItemGroup>
     <!-- test projects; ANcpLua.Ward comes with the SDK since 6.1 (a reference of its own is NU1504) -->
     <PackageVersion Include="xunit.v3.mtp-v2" Version="4.0.4" />
     <PackageVersion Include="AwesomeAssertions" Version="9.6.0" />
     <PackageVersion Include="AwesomeAssertions.Analyzers" Version="9.0.8" />
     <!-- where CI passes report-github to the test run -->
     <PackageVersion Include="GitHubActionsTestLogger" Version="3.0.6" />
     <PackageVersion Include="Microsoft.Testing.Platform" Version="2.5.3" />
     <!-- analyzer and source generator projects -->
     <PackageVersion Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0" />
   </ItemGroup>
   ```

   A test project references `xunit.v3.mtp-v2`, `AwesomeAssertions` and `AwesomeAssertions.Analyzers`
   (`PrivateAssets="all"`), adds `<Using Include="Xunit" />` and `<Using Include="AwesomeAssertions" />`,
   and sets `<TestingPlatformCommandLineArguments>--report-xunit-trx</TestingPlatformCommandLineArguments>`
   where CI reads the TRX file. An analyzer or generator project references `Microsoft.CodeAnalysis.CSharp`
   with `PrivateAssets="all"` and sets `EnforceExtendedAnalyzerRules`. ANcpLua.Ward, which replaced the
   ANcpLua.Analyzers that 5.x injected, is the analyzer package of the ANcpLua repositories; the SDK installs
   it since 6.1. The banned APIs come with the SDK again from 6.2 ("Moving to 6.2").
6. **Check.** `dotnet msbuild <project> -getProperty:AnalysisMode` prints `None` for a project the SDK
   reaches. Then run the repository's gate with `-c Release`. A repository that referenced the SDK as a
   package gets the defaults and the language conventions for the first time where it did not set them
   itself: `Nullable` can report nullable warnings, `ImplicitUsings` can make a type name ambiguous,
   `Features` `strict` can report compiler warnings that were silent before (such as CS7023), and
   warnings failed CI and Release builds through 6.2 (on 7.0, only where the repository sets
   `TreatWarningsAsErrors`).

   `GenerateDocumentationFile` needs a decision in such a repository; none of nami, dotcov,
   ancplua-fprog, ancplua-task-engine and csharp15 sets it (2026-12-11). With documentation files on,
   the compiler checks every XML comment and reports a malformed one as CS1570 or a `param` tag without
   its parameter as CS1572 (one bad comment gave four CS1570 and two CS1572 in the review of
   2026-12-11; 5.1.25 reported none). Those stay warnings in the rule set (failing CI and Release builds
   through 6.2, or wherever the repository enables `TreatWarningsAsErrors` on 7.0). Either fix the comments, or set `<GenerateDocumentationFile>false</GenerateDocumentationFile>`
   in `Directory.Build.props` after the `Sdk` element.

## Moving to 6.2

6.2 adds and takes away nothing a project has to declare; four things change what a build reports.

1. **Banned APIs.** Every C# project gets RS0030 for the APIs in `Config/BannedSymbols.txt` and
   `Config/BannedSymbols.NewtonsoftJson.txt`, a warning in a Debug build (and an error in CI and Release through 6.2; removed in 7.0).
   6.0.0 to 6.1.x had no list; 5.x gave it to its project-SDK consumers only. Replace each call with what
   the message names. The clock (`DateTime.Now`, `DateTime.UtcNow` and the `DateTimeOffset` pair) is not on
   the list: Ward's WD3001 reports it since 6.1, outside test projects and unless `<Ward>off</Ward>`. A
   repository that copied 5.1.28's `BannedSymbols.txt` after 6.0, as Paperless and ErrorOrX did, removes
   its copy: each line the SDK's list also has is reported as RS0031 (duplicate), 38 in ErrorOrX and 47 in
   Paperless (identical entries, 2026-12-13). The SDK's list is 5.1.28's without the six `Math.Round` and `MathF.Round` lines
   (ANcpLua.Analyzers dropped that check as AL1314 in 3.3.0, because the rounding mode is the calculation's
   decision). The `Microsoft.CodeAnalysis.BannedApiAnalyzers` reference can go too; kept, it wins over the
   SDK's copy of the analyzer.
2. **CI detection.** A flag counts with any value but `0`, `false`, `no` and `off`, so `CI=1` and
   Woodpecker's `CI=woodpecker` count as CI (turning warnings into errors through 6.2; removed in 7.0), and `BUILDKITE`, `DRONE`, `JENKINS_URL`,
   `BITBUCKET_BUILD_NUMBER` and `CODEBUILD_BUILD_ID` count alone. A test that expects a build without CI
   clears all of these variables, not only `CI`.
3. **No static-graph restore.** A target that restores a generated project no longer needs
   `RestoreUseStaticGraphEvaluation=false` in its `Properties` (nami `tests/GeneratedFixtures.targets`).
4. **A package reference with `ExcludeAssets`** fails too: the package's content file stops the compiler
   with CS1029, whose message is ANCPSDK004's.

## Related

- [Ward](https://github.com/ANcpLua/Ward) — `ANcpLua.Ward`, rules for mistakes coding agents make, and the
  `ward` command that gives each rule's fix; the SDK installs the package

---

*Initial architecture inspired by [Meziantou.NET.Sdk](https://github.com/meziantou/Meziantou.NET.Sdk).*
