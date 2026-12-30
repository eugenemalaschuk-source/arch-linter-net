# Tasks

## 1. Establish the baseline

- [x] 1.1 Reuse the #502/#1123 task-occurrence workload catalog to build sparse and co-labelled scored-file fixtures; verify the fixture dimensions and canonical result identity with focused NUnit tests.
- [x] 1.2 Capture current-revision scorer timing, allocations, output evidence counts/bytes, and approximate managed-heap deltas at three sparse sizes plus overlapping shapes; record source-derived full-scan counts and explicitly mark unavailable phase-share or peak-memory values in the issue evidence artifact.

## 2. Index task occurrences and protect semantics

- [x] 2.1 Build each candidate's ordered TaskKey occurrence index once and merge pair-specific posting lists to produce exclusive evidence; verify existing `HistoryBottleneckScorerTests` pass.
- [x] 2.2 Add deterministic work-count assertions for the 100/500/1000 sparse cases and a co-labelled dense case, including required exclusive IDs and provenance; verify examined occurrences grow with postings and pair evidence rather than full-history scans per pair.
- [x] 2.3 Compare complete pair evidence and score behavior against the legacy filter oracle for shuffled file events, task aliases/multiple matches, shared commits, BigInteger timestamps, and temporal quantization; verify the focused scorer test suite passes.

## 3. Measure and close the change

- [x] 3.1 Rerun the same #502/#1123 scorer workloads after indexing and capture timing, allocations, output evidence counts/bytes, and approximate managed-heap deltas; record actual-versus-expected effect and explain material variance in the issue evidence artifact.
- [x] 3.2 Run focused Core scorer tests, `make fmt`, `make public-api-check`, relevant architecture lint, and OpenSpec validation; inspect formatting and the complete diff.
- [x] 3.3 Synchronize and archive the OpenSpec change, then run `openspec validate --all` and inspect the synchronized history specification.

## Workflow follow-up

- Archive this OpenSpec change after implementation, tests, and evidence are synchronized.
