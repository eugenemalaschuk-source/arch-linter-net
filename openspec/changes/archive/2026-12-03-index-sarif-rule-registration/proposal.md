# Proposal

## Why

Validation report composition repeatedly scans the growing SARIF rule array while adding imported, applicability, and canonical-annotation diagnostics. This makes rule registration grow with findings multiplied by distinct rules, and a later alphabetical rule sort can leave an annotation result's `ruleIndex` pointing at a different rule.

## What Changes

- Use one per-run ordinal rule registry, seeded from existing native rules and shared by each diagnostic composition path.
- Preserve the first descriptor for duplicate IDs, imported rule namespaces, result order, diagnostic properties, and existing JSON/SARIF output fields.
- Sort the final rule table once by ordinal rule ID and remap existing `ruleIndex` values to the final table.
- Add scale and mixed-source regression coverage. Keep JSON document assembly unchanged unless separate measurements show a useful bounded benefit.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sarif-diagnostics-output`: require any emitted `ruleIndex` to resolve to the rule whose ID matches that result's `ruleId` after final deterministic rule ordering.

## Impact

The change is limited to validation SARIF composition in the CLI and its tests. It adds no public API, schema, package dependency, or release-authority change. Registration becomes one ordinal dictionary lookup per finding plus final rule ordering and result-index remapping.
