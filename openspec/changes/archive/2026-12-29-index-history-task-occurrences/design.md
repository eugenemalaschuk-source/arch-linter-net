# Design

## Context

`CreateCandidate` already orders a file's canonical `CommitEvidence` records before deriving task keys and pairs. The current pair loop repeatedly filters that complete ordered list for both keys. The new index can use each record's position in this already ordered list as occurrence identity, retaining exact output order even when input file events are shuffled.

## Goals / Non-Goals

**Goals:**

- Prepare one ordered posting list per distinct `TaskKey` for each candidate.
- Find pair-exclusive evidence by merging only the two posting lists for each pair.
- Keep full evidence and score semantics unchanged, and expose deterministic work counts to focused tests.
- Compare sparse pair output and overlapping workloads using the existing #502/#1123 workload catalog.

**Non-Goals:**

- Change task extraction, pair independence, interval math, provenance, report format, or scoring weights.
- Claim output-independent linear complexity for dense occurrence lists or large pair evidence.
- Add a general benchmark framework, cache, shared service, or public API.

## Decisions

### Index occurrences by canonical file-commit position

Build `TaskKey -> ordered occurrences` while walking the canonical file-commit list once. Store the file-commit position with each occurrence so a commit carrying both keys can be excluded by matching positions. Deduplicate repeated `TaskKeys` within one `CommitEvidence` for the index, matching the existing `Contains` semantics; a repeated file event at another list position remains a separate occurrence, matching the existing filters.

### Merge the two pair lists

For each unordered pair in the existing sorted key order, advance two position-ordered lists. Equal positions are co-labelled evidence and are excluded from both sides. Lower positions are appended to that side's exclusive list; remaining tails are appended after one list ends. Pass the resulting canonical evidence lists to the existing pair projection so commit IDs, provenance, interval endpoints, arbitrary-precision gaps, quantization, and scores keep their current rules.

This changes sparse one-task-per-commit work from `2 * C * choose(T, 2)` full-history predicate examinations to one `U`-occurrence index build, `2 * choose(T, 2)` pair-list entry examinations, and the required pair evidence materialization. Across arbitrary inputs the pair traversal is bounded by the posting-list lengths used for each pair, and total cost also includes emitted exclusive IDs and provenance records. Dense co-labeling and large output remain separately measured.

### Keep work counters out of timed measurements

Return deterministic index, pair-list visit, exclusive-ID, and provenance counts only when the focused work test requests them. Ordinary scoring avoids retaining counters. The explicit measurement harness consumes the existing #502/#1123 task occurrence catalog and reports scorer time, allocations, output evidence counts/bytes, and approximate managed-heap delta; process peak memory and whole-CLI phase share remain explicitly not measured if the in-process scorer boundary cannot establish them.

## Risks / Trade-offs

- **Temporary index increases per-candidate retained memory by O(U)** → Measure sparse and overlapping catalog workloads separately; reject the design if measured memory growth outweighs the reduced scans on the issue's success workloads.
- **Dense postings can still require repeated pair-list traversal and extensive evidence arrays** → Report pair-list visits, exclusive IDs, provenance records, output bytes, and allocations; make no universal speedup claim.
- **Occurrence order or duplicate handling could change evidence** → Use canonical file-commit positions, compare every evidence field against an old-filter reference in tests, and retain randomized/shuffled, multi-match, co-labelled, and BigInteger timestamp cases.

## Migration Plan

No persisted data or public API migration is needed. The change ships with the internal scoring implementation; revert the focused implementation if its semantic or measured resource gates fail.
