# Proposal

## Why

`HistoryBottleneckScorer` scans every file commit for both keys in every possible task pair. With one task per commit, this performs cubic history membership work even though the required pair evidence is quadratic. Indexing canonical task occurrences lets the scorer scale with prepared occurrences, pair work, and evidence it must emit.

## What Changes

- Build canonically ordered file-commit occurrence lists by `TaskKey` once for each scored file candidate.
- Derive each pair's exclusive occurrences from only its two indexed lists, excluding commits that carry both keys.
- Keep pair order, aliases and multiple matches, exclusive commit IDs, provenance, intervals, exact timestamp arithmetic, temporal quantization, and scores unchanged.
- Add deterministic work-count and semantic regressions, and retain environment-labelled before/after timing and memory evidence using the existing #502/#1123 benchmark approach.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `release-architecture-forensics`: Specify indexed pair-evidence construction and make required serialized commit IDs and provenance part of the output-dependent cost.

## Impact

- `src/ArchLinterNet.Core/History/Analysis/HistoryBottleneckScorer.cs` and focused Core History tests.
- Internal benchmark evidence under the existing `docs/internal/large-solution-benchmarking` authority; no new benchmark framework or public API.
- No dependency or package changes.
