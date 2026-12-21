# CLAUDE.md - tools/

Build-time code generators for SDK maintenance. These are standalone executables, not part of the SDK package.

## ConfigFilesGenerator

Generates the analyzer configuration files of the shared rule set:

```bash
dotnet run --project tools/ConfigFilesGenerator
```

**Output:**
- `src/Config/Compiler.editorconfig` - the IDE rules of the installed SDK's code-style analyzers
- `src/Config/Analyzer.<package>.editorconfig` - every rule of each analyzer package the generator finds

It finds packages in the `PackageReference` and `GlobalPackageReference` items of the project, props and
targets files under `src/`, and their dependencies, except ANcpLua.Ward, whose rules keep the states Ward
gives them. A version comes from the item, else from `Directory.Packages.props`, else it is the newest on
nuget.org, prereleases included; an item whose version is a `$(...)` property is skipped. It takes Microsoft.CodeAnalysis.NetAnalyzers at the version of
`global.json`'s `sdk.version`, the package that ships with that SDK.

The generator keeps the severity and the comment lines a rule already has. In the curated files of the
shared rule set (`Compiler.editorconfig` and `Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig`)
it writes a rule it sees for the first time as `none` with `# Off: Not curated yet`, so no rule turns on
without a decision (`docs/specs/shared-rule-set.md`). For other analyzer packages a new rule keeps its
authors' default severity.

It writes no file for a package it no longer finds and deletes none either: when a package leaves the
set, delete its `Analyzer.<package>.editorconfig` and its nuspec line by hand (6.0 removed five, for the
packages 5.x injected).

## When to Run

After raising a package in `Directory.Packages.props` or the SDK in `global.json`. CI runs it before
every pack and, on `main`, commits what it changes (`.github/workflows/nuget-publish.yml`). Run it
yourself to see the result before a push.

## Implementation Notes

- Auto-detects the repo root via the `.git` folder (or file, in a worktree)
- Uses `Meziantou.Framework.FullPath` for path handling
- Targets net11.0, is excluded from the SDK package
