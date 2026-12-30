# Tasks

## 1. Establish the baseline

- [x] 1.1 Extend the existing benchmark observer and History capture path to count cluster edge visits and time cluster construction, then verify the baseline counts against the #502/#1123 disconnected and dense workload shapes.
- [x] 1.2 Capture and retain `before.json` for the six catalog workload sizes, including exact revision/input identity, canonical cluster hashes, phase share, elapsed time, allocations, and retained managed-heap deltas.

## 2. Assign edges once

- [ ] 2.1 Record component IDs during cohort traversal and bucket threshold-qualified edges in one cohort pass; add deterministic tests for disconnected pairs, a dense component, mixed cohorts, threshold boundaries, reordered input, and the null-threshold path.
- [ ] 2.2 Capture and retain `after.json` from the same runner and catalog inputs; verify per-workload canonical hashes match the baseline and edge assignment visits fall from E×component-count to E for disconnected pairs.

## 3. Validate and close

- [ ] 3.1 Run focused History co-change tests, the Core test project, formatting, and relevant OpenSpec validation; inspect the final diff and confirm the main spec is synchronized by archiving this change.

## Workflow follow-up

- Archive this change after implementation, tests, and evidence are synchronized, then run `openspec validate --all`.
