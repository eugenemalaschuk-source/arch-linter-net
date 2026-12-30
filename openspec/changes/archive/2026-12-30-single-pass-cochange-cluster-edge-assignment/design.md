# Design

## Context

The current History builder filters each cohort's full qualifying edge list for every connected component. The existing #502/#1123 catalog already materializes the required disconnected and dense co-change graph shapes at three sizes. The Core `BenchmarkWorkObserver` is the established opt-in seam for deterministic work counts and scoped benchmark timings.

## Goals / Non-Goals

**Goals:**

- Discover each cohort's connected components and map incident vertices to component buckets.
- Assign each qualifying cohort edge to its component once, then retain the existing edge sort, maximum, aggregate, and quantization behavior.
- Capture comparable baseline and post-change operation counts, canonical result hashes, elapsed time, allocations, and retained managed-heap deltas on the catalog workloads.
- Verify that a null significance threshold does not enter cluster construction.

**Non-Goals:**

- Changing co-change weights, thresholds, ranks, cohorts, JSON or Markdown shapes, or public APIs.
- Adding a benchmark framework or modifying the shared #502 workload catalog.
- Claiming process peak memory or universal wall-clock improvements from the local capture.

## Decisions

1. **Discover components before assigning edges.** Build adjacency from qualifying edges, traverse vertices in canonical start order, and record each vertex's component membership while collecting canonical members. Then make one pass over the qualifying edges to append each edge to its component bucket. An edge belongs to one component because both endpoints were connected by that edge. This avoids a per-component membership set plus a full edge scan.

   A DFS that accumulates unique edges was considered. It would visit the adjacency entry for each endpoint and require duplicate suppression. Component IDs plus one edge pass make the assignment count direct and avoid a per-component edge hash set.

2. **Keep required ordering and scalar calculations in place.** Sort each member list and each edge bucket with the existing comparers. Compute maximum and aggregate from the same threshold-qualified edges and apply the existing nine-place half-even quantization. Sort final clusters with the existing comparator.

3. **Extend the existing optional benchmark observer.** Add a low-cardinality edge-assignment visit count and cluster-build timer to `BenchmarkWorkObserver`; normal production calls pass no observer and incur no instrumentation work. Before capture, the old per-component filter records every edge examined. After the algorithm change, the one-pass bucket assignment records each qualifying edge once.

4. **Reuse catalog fixtures for measurement.** The explicit evidence capture reads the #502/#1123 disconnected-pair and dense-component workloads, materializes production graph inputs, performs warmed repeated samples, and hashes canonical cluster results. It records the current thresholded build phase and a no-threshold comparison for the same graph so the target phase share is bounded against complete graph construction.

## Risks / Trade-offs

- **Temporary bucket storage may change allocation and retained-heap behavior.** Measure allocations and approximate retained managed-heap deltas on all catalog sizes; keep the buckets as the returned cluster edge lists rather than copying them unnecessarily.
- **An edge could be placed in a bucket for the wrong cohort or component.** Keep grouping by the existing unordered endpoint-category cohort, and assert canonical edge membership and output identity across mixed-cohort and reordered-input fixtures.
- **Instrumentation can perturb timings.** Capture before and after with the same observer and runner; report deterministic work as primary evidence and label time and heap values as environment-specific.

## Migration Plan

No persisted data or public API migration is required. Capture baseline evidence with the existing algorithm, apply the one-pass assignment, capture the same workloads again, synchronize the spec through `openspec archive`, and run the focused History/Core validation.
