# Proposal

## Why

Fourth PR #1174 review: requiring `analysis.target_framework` for every multi-targeted project rejected a case project discovery already resolves unambiguously from a single ready build output, causing needless `Unknown` ownership and fallback diagnostics.

## What Changes

- Use the framework already selected by project discovery (from its resolved output artifact) before reporting an indeterminate build context.
- Keep `analysis.target_framework` as the authoritative override; keep `Unknown` when discovery has no unique selection and no override exists.
- Add a regression where a multi-targeted project has exactly one discovered output and no global override.

## Capabilities

### New Capabilities

- None.

### Modified Capabilities

- `project-aware-roslyn-analysis`: framework selection order includes discovery-selected output.

## Impact

- `ArchitectureMethodBodyPreparationCache` framework selection only; no public API or schema change.
