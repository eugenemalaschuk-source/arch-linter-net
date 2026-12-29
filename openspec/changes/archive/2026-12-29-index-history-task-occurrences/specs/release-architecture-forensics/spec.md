# Spec Delta

## ADDED Requirements

### Requirement: Indexed bottleneck pair evidence scales with occurrences and required output
For each retained logical-file candidate, canonical task-key/file-commit occurrences SHALL be prepared once in canonical file-commit order. Pair-exclusive evidence SHALL be derived from only the two occurrence lists for that pair, excluding file commits that contain both keys. The work model SHALL include task-occurrence indexing, pair-list traversal, and required exclusive commit-ID and provenance materialization; no output-independent bound is implied for arbitrary dense inputs.

#### Scenario: Sparse single-task-per-commit history
- **WHEN** a file has T canonically ordered commits with exactly one distinct task key per commit
- **THEN** preparation examines each task-key/commit occurrence once and pair evidence work scales with the T(T-1)/2 candidate pairs and the exclusive IDs and provenance records required by those pairs, without scanning all T file commits for each pair

#### Scenario: Co-labelled commit does not establish independence
- **WHEN** a file commit contains both task keys of a candidate pair
- **THEN** that commit is excluded from both pair-exclusive occurrence lists and cannot establish independence by itself

#### Scenario: Dense overlap and large evidence output
- **WHEN** task occurrence lists overlap densely or a candidate emits many exclusive IDs and provenance records
- **THEN** measured work and allocation evidence includes pair-list traversal and required output materialization and makes no output-independent O(C+T²) claim
