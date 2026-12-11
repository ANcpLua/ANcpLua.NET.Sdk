# CLAUDE.md - tools/

Build-time code generators for SDK maintenance. These are standalone executables, not part of the SDK package.

## Tools

### SdkGenerator

Generates `Sdk.props` and `Sdk.targets` files for each SDK package variant.

```bash
dotnet run --project tools/SdkGenerator
```

**Input:** Reads SDK structure from `src/Build/` directory
**Output:** `src/Sdk/ANcpLua.NET.Sdk/Sdk.props`, `src/Sdk/ANcpLua.NET.Sdk.Web/Sdk.props`, etc.

The generator creates the import chain for each SDK variant, ensuring:
- Correct base SDK import (Microsoft.NET.Sdk vs Microsoft.NET.Sdk.Web)
- Proper ordering of props/targets imports
- Variant-specific features per SDK type

### ConfigFilesGenerator

Generates configuration files from analyzer packages:

```bash
dotnet run --project tools/ConfigFilesGenerator
```

**Output:**
- `src/Config/Analyzer.*.editorconfig` - All analyzer rule IDs for explicit severity control
- `src/Config/BannedSymbols.*.txt` - Banned symbols from library public API surfaces

The generator keeps the severity and the comment lines a rule already has. In the curated files of the
shared rule set (`Compiler.editorconfig` and `Analyzer.Microsoft.CodeAnalysis.NetAnalyzers.editorconfig`)
it writes a rule it sees for the first time as `none` with `# Off: Not curated yet`, so no rule turns on
without a decision (`docs/specs/shared-rule-set.md`).

An analyzer package that ships `buildTransitive/editorconfig/Default.editorconfig` in the two states owns
its rules' states (ANcpLua.Analyzers from 3.2.0; `PackageRuleStates.cs`). For each rule its analyzers
report, the generator takes the severity and the `# Fix:` or `# Off:` line from that file and keeps none
of the SDK file's own lines. A rule the file does not decide, or decides as `suggestion` or without its
line, is written as `none` with an `# Off:` line that names the package; a rule the package deletes drops
out, because only reported rules are written. Both mismatches print a line. A file at that path that
decides no rule in the two states counts as no file, so another package's file of that name changes
nothing. `PackageRuleStatesTests`
covers them, and `RuleSetTests` A2 checks the written file. For other analyzer packages a new rule keeps
its authors' default severity.

## When to Run Each Tool

| Tool                 | Run When                                                    |
|----------------------|-------------------------------------------------------------|
| SdkGenerator         | After modifying SDK import structure or adding new variants |
| ConfigFilesGenerator | After updating analyzer package versions in Version.props   |

CI runs both before every pack and, on `main`, commits what they change
(`.github/workflows/nuget-publish.yml`). Run them yourself to see the result before a push.

## Implementation Notes

All tools:
- Auto-detect repo root via `.git` folder traversal
- Use `Meziantou.Framework.FullPath` for path handling
- Target net11.0
- Are excluded from SDK package (standalone executables)

## Adding a New Tool

1. Create new project in `tools/<ToolName>/`
2. Reference common utilities if needed
3. Add to solution file
4. Document purpose and usage in this file
