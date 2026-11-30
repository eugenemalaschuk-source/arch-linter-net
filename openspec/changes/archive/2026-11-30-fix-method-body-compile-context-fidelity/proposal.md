# Proposal

## Why

Third PR #1174 review found that the authoritative compile inventory was evaluated with MSBuild defaults: `Configuration` and `TargetFramework` were part of the cache key but never passed to the resolver, so a Release policy could use Debug-only `Compile` items as ownership evidence.

## What Changes

- Pass `analysis.configuration` and the resolved target framework into the design-time build as MSBuild global properties.
- Select a single target framework from project discovery plus `analysis.target_framework`; an indeterminate context yields `Unknown` and an explicit diagnostic, never a directory-based owner.
- Add unit and end-to-end regressions for configuration-scoped `Compile` items and target-framework selection.

## Capabilities

### New Capabilities

- None.

### Modified Capabilities

- `project-aware-roslyn-analysis`: compile ownership must be evaluated for the analysed build configuration and target framework.

## Impact

- `IArchitectureProjectRoslynContextResolver`, its implementation, and `ArchitectureMethodBodyPreparationCache`.
- Core tests only; no public API, schema, or CLI changes.
