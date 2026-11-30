# Proposal

## Why

Issue #1162: when several Unity-generated projects live in the same repository-root directory, method-body source ownership is decided by directory-prefix length and ties select the first policy project. An Editor-only source file with an intentionally overlapping runtime namespace was therefore reported with `source_assembly=FirstIce.Game` instead of its real compile owner `FirstIce.Game.Editor`, producing false UnityEditor API findings in a real consumer report. The evaluated `@(Compile)` inventories are already available at check time but are ignored; ownership that cannot be resolved must be reported as uncertainty, never as an arbitrary assembly.

## What Changes

- Resolve method-body source owners from evaluated project `Compile` files when those inventories are available, instead of relying on project-directory prefix ties.
- Preserve namespace selector semantics: source files are still selected by the contract's layer namespace; only the assembly-owner evidence changes.
- Report an explicit project-aware fallback diagnostic when compile ownership is ambiguous, shared, or absent, rather than attributing the source to an arbitrary project.
- Keep the existing directory-based resolution for the non-ambiguous case where no evaluated inventory can be consulted, and keep the existing fallback compilation and IL analysis paths unchanged.
- Add regression coverage for two same-directory projects with disjoint explicit `Compile` items, reversed project order, linked/shared files, and missing ownership.

## Capabilities

### New Capabilities

- None.

### Modified Capabilities

- `project-aware-roslyn-analysis`: the "Map matched source files to an owning discovered project" requirement now prefers evaluated compile ownership, treats equal-specificity/sharing as unowned, and requires an explicit diagnostic for unresolved ownership.

## Impact

- `src/ArchLinterNet.Core/Execution/ArchitectureMethodBodyPreparationCache.cs` (ownership and fallback reason).
- Core tests for method-body project-aware preparation and evidence; no public API, payload, CLI, or policy-schema changes.
- No changes to namespace selection, ignore semantics, dependency/coverage contracts, or public API snapshots.
