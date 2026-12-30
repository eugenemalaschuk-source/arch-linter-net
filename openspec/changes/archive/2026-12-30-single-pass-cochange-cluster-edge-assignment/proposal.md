# Proposal

## Why

When co-change clustering is enabled, the current builder scans the full threshold-qualified edge cohort once for every connected component. A cohort with many independent pairs therefore performs quadratic edge-assignment work even though the required graph and output are linear in the number of edges.

## What Changes

- Assign each threshold-qualified edge to its connected component in one cohort pass after component discovery.
- Preserve existing cohort boundaries, threshold inclusion, canonical member and edge ordering, and cluster scalar aggregation.
- Reuse the #502/#1123 disconnected and dense History workloads for deterministic work counts and environment-labelled before/after timing and memory evidence.
- Keep the null-threshold path free of cluster computation.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `release-forensics-history-cli`: require co-change component discovery and edge assignment to use linear graph work plus existing canonical sorting.

## Impact

Changes are limited to the Core History co-change graph builder, its internal benchmark observer, focused NUnit tests, the existing History benchmark evidence harness, and the History OpenSpec requirement. No public API, package dependency, CLI option, or output schema changes are expected.
