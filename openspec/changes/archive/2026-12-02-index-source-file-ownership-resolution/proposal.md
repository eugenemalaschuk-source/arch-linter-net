# Proposal

## Why

`ArchitectureSourceFileFactTraversal` scans every ownership entry for each source file, then materializes and sorts all matching ancestors. Large source-fact scans therefore repeat work proportional to the product of file and ownership-entry counts, even though ownership depends only on exact paths and path ancestors.

## What Changes

- Prepare exact-path ownership buckets and a segment-aware nearest-ancestor index once for a source scan.
- Preserve exact-match multiplicity, nearest-ancestor ambiguity, `Ordinal` path comparison, root-directory ownership, and nullable unknown ownership.
- Check exact file paths before any cached directory result and reuse directory ancestor results after exact-path misses.
- Exclude generated inputs before ownership lookup where the existing diagnostic and input-tracking behavior is preserved.
- Add deterministic work-count and semantic regression coverage, plus issue-specific before/after resource evidence using the existing #502/#1123 benchmark foundation.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `source-file-fact-index`: Make existing exact-path precedence, ambiguity, and path-comparison semantics explicit for source-file assembly ownership.

## Impact

The change is limited to Core source-file fact traversal and its internal test/performance evidence. It adds no public API or dependency changes. Method-body source ownership remains governed by its separate compile-inventory policy.
