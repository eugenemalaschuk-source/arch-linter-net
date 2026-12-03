# Design

## Context

See [proposal.md](proposal.md) for the motivation. The current traversal stores normalized `(path, assembly)` entries, checks all entries for exact matches per file, then scans and sorts all entries again when no exact match exists. The ownership policy is `StringComparer.Ordinal`; exact matches require exactly one entry, while ancestor matches use the longest matching path and resolve only when that path names one distinct assembly. The project-source index runs as part of a bounded-parallel source scan.

## Goals / Non-Goals

**Goals:**

- Remove ownership-entry scans and ancestor sorting from the per-file hot path.
- Preserve the behavior specified in the source-file-fact-index delta, including duplicate-entry ambiguity and path-segment boundaries.
- Keep index construction and its retained state within one lazy source-fact traversal session.
- Produce deterministic operation-count evidence and environment-labelled timing, allocation, and retained-memory results using the existing #502/#1123 foundation.

**Non-Goals:**

- Change method-body compile-inventory ownership or its comparer/tie policy.
- Change generated-file rules, source-fact outputs, diagnostics, public APIs, or cross-request caching.
- Create a separate benchmark framework or claim a universal speedup threshold.

## Decisions

### Build one ordinal path-to-entry index per source-fact scan

Store each normalized ownership path in an ordinal dictionary whose bucket summarizes entry count, the first assembly name, and whether another distinct ordinal name appears. Preparation is proportional to ownership entries; duplicate exact entries retain their multiplicity for ambiguity, while ancestor resolution is constant-time even when many entries share a path. For a file, check the exact normalized path first. If absent, walk its parent paths by `/` segment toward `.` and select entries at the greatest normalized path-string length, matching the prior resolver's ordering. A deeper path normally outranks every remaining ancestor; the search continues through `.` when a one-character segment path ties with the root path `.`. Equal-length candidates resolve only when their combined entries name one distinct ordinal assembly. An exact bucket resolves only when it contains one entry. This removes candidate sorting and full-entry scans while preserving the root/one-character ambiguity edge case.

An ancestor trie was considered. Walking parent paths through the prepared ordinal dictionary is simpler, preserves the existing slash-boundary policy directly, and bounds lookups by path depth. It avoids per-file candidate lists and sorting.

### Cache directory results only after exact-path misses

Each source-root partition owns a local directory-result cache. Exact path lookup always runs first, so a file-specific owner cannot be hidden by an earlier directory result. Local caches avoid shared mutable state in bounded-parallel scans; repeated files in a directory reuse its resolved or unknown ancestor result. Bound each cache to the number of unique owner paths so distinct source directories cannot make cache memory grow with `F`; the cache is discarded with its root scan and is not retained by the index.

### Keep preparation lazy and normalize configured roots once

Create the retained ownership index when source scanning first begins, then reuse it for that traversal session. Normalize and ordinal-deduplicate configured source roots once before comparing them with discovered project directories. Preserve the baseline discovered-root derivation: normalize the project file path, derive its parent directory, then normalize that directory again before adding the ownership key. This second pass is observable for a project at `src/App /Project.csproj`: its historical ownership key is `src/App`, so a file at `src/App /Owned.cs` stays unowned. Explicit ownership entries are normalized once. The index accepts the final keys verbatim and never normalizes them itself; this avoids a further non-idempotent pass after the builder has established baseline semantics. Continue to retain the current source-entry builder as the authority for which discovered projects participate.

Generated-file exclusion uses the same path relative to the configured source root and runs before ownership lookup. Existing outside-root checks, read behavior, consumed-input tracking, and generated-file filtering semantics remain in force.

### Reuse existing work-observation and benchmark conventions

Add fixed-key internal counters for indexed ownership entries, exact probes, ancestor probes, and directory-cache hits/misses/stores. Ordinary deterministic tests will vary ownership-entry count `P` and source-file count `F` independently at three sizes; only the explicit benchmark measures time, allocations, and retained memory. The before/after evidence will record the baseline revision and reproducer, operation model, targeted phase share, per-file allocations, and retained index memory. Environment-dependent values remain explicitly not measured when unavailable.

For a no-exact-match path, the current resolver performs `P` exact comparisons and `P` ancestor comparisons per file, plus sorting its ancestor candidates: approximately `2FP` entry comparisons and `O(FK log K)` sorting for `K` matching ancestors. The indexed path performs `P` entry registrations, one exact dictionary probe per eligible file, and ancestor dictionary probes bounded by directory depth on uncached directories.

### Baseline and acceptance gate

The before run is recorded in [issue-1131 source-file ownership evidence](../../../docs/internal/large-solution-benchmarking/issue-1131-source-file-ownership-evidence.md). Its instrumentation patch and raw results must be retained beside the evidence so the historical resolver can be rerun from base revision `ed3e70a887b6cd692b299d5f2e33d8046a9e9f75`. The explicit independent `P=2/8/24`, `F=8/32/96` matrix measures the prior `2FP` entry examinations. The production preparation step still compares discovered project roots against configured source roots, an `O(P×R)` operation where `R` is the number of source roots; the ownership microbenchmark uses explicit ownership and does not measure that setup path.

The issue-specific success threshold is that the largest indexed preparation-plus-resolution median beats the best measured baseline resolver sample (`0.6634 ms`), per-file resolver allocation is below `1,112` bytes, deterministic entry examinations reach zero, and semantic digests match. The kill criteria are semantic drift, a remaining per-file `P` scan, failure to beat that measured baseline threshold, or retained state growing with `F` after scanning. Small-shape timing is descriptive because the baseline has sub-millisecond samples with wide outliers; deterministic work and allocation remain the gates there. Candidate source-scan timings vary across independent runs; the evidence therefore makes no whole-scan speedup claim.

## Risks / Trade-offs

- **Retained index memory grows with ownership paths and entries** → measure the live index on the same independent `P`/`F` shapes and keep one index per lazy analysis session.
- **Ancestor handling could accidentally treat a string prefix as a path parent** → walk only `/`-delimited parent paths and test sibling prefixes such as `src/App` versus `src/App2`.
- **Duplicate entries could be collapsed during indexing** → retain every owner entry in each path bucket and test duplicate exact owners with identical assembly names.
- **Early generated exclusion could change tracked inputs or diagnostics** → use the existing generated predicate and assert scan counters, consumed inputs, and resulting source facts.
- **Timing samples may be dominated by I/O or test-runner noise** → use deterministic operation counts as the acceptance gate and label environment-sensitive samples with their timer boundaries and observer overhead.
