# Proposal

## Why

Second review of PR #1174 found that the all-inventories-unavailable directory fallback could assign a single owner to a contract whose matched files include an orphan outside every project directory, reproducing the false attribution the PR is meant to remove.

## What Changes

- Require the directory fallback to have exactly one nearest owner for every matched file and the same owner for all files; otherwise no owner and an explicit diagnostic.
- Add fast unit regressions using deterministic fake compile inventories, including the mixed owned+orphan case and cold-session evaluation counts.
- Keep the build-bound E2E fixture physically split across Runtime/Editor directories so linked/shared regressions fail on the prior implementation.

## Capabilities

### New Capabilities

- None.

### Modified Capabilities

- `project-aware-roslyn-analysis`: directory fallback invariants when no compile inventory is available.

## Impact

- `ArchitectureMethodBodyPreparationCache` fallback branch and its tests only; no public API, schema, or CLI changes.
