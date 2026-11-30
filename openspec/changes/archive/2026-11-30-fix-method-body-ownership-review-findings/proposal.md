# Proposal

## Why

Code review of PR #1174 found that the initial fix still allowed directory proximity to act as proof of exclusive compile ownership, silently dropped failed project evaluations from the owner search, changed the source-assembly identity of the legacy directory-only fallback, and placed a build-subprocess fixture into the unit bucket.

## What Changes

- Resolve ownership from evaluated compile inventories for all discovered projects whenever any inventory is available; directory proximity is used only when no inventory can be consulted.
- Keep unknown project-evaluation states visible: a positive match combined with an unevaluated potential owner is not unique ownership.
- Restore the prior `source-assembly` identity for the explicitly permitted unambiguous directory-only fallback.
- Register the build-bound fixture in the repository's E2E/unit CI filters.
- Add regressions for linked files physically inside another project's directory, shared files, and partial evaluation failure.

## Capabilities

### New Capabilities

- None.

### Modified Capabilities

- `project-aware-roslyn-analysis`: ownership scenarios for linked/shared files and partially unavailable inventories; diagnostics for unverifiable ownership.

## Impact

- `src/ArchLinterNet.Core/Execution/ArchitectureMethodBodyPreparationCache.cs`.
- Core tests and `make/test.mk` test-bucket filters.
- No public API, policy schema, or CLI changes.
