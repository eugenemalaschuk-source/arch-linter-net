# Issue #1143 source-set and public API lookup evidence

Updated: 2026-12-31. Lifecycle role: post-v0.10.1 performance stabilization. This is a
task-scoped in-process microbenchmark using the existing #502/#1123 evidence approach. It does not
claim a whole-analysis or CLI speedup.

## Scope and method

The source-set fixture independently scales layer universe size to 32, 128, and 512 entries. Each
resolver handles four authored namespace globs and eight explicit members. The public API fixture
independently scales unmatched wildcard declarations and actual identity groups over 32, 128, and
512, producing a 3×3 matrix. Each timing/allocation row is the median of seven warm samples; raw
samples, deterministic counters, runtime details, and canonical SHA-256 values are retained in the
[`before`](evidence/issue-1143/before-test-output.txt) and
[`after`](evidence/issue-1143/after-test-output.txt) test output.

Environment: .NET 10.0.16, Windows 10.0.26300, x64, 16 logical processors. Both captures used the
same Release command and workload fixture code. The baseline uses product revision
`6d87b8a4f0e3f0e72b967c7d199f1269b2a36210` with measurement-only counters; the candidate capture
uses product revision `a457bef5e29d34d15b7add3ddb720f89cbc8835f`. The counters do not alter the public API or
`analysis-profile/v1`.

## Decision gate and end-to-end boundary

The before/after fixtures measure the complete direct source-set resolver and the complete legacy
`PublicApiSnapshotDiffer.Diff` operation. The source-set resolver's share of policy loading or full
analysis, and the diff's share of a consumer CLI run, were not measured. For a relevant full path
with baseline phase share `p` and local speedup `s`, Amdahl's bound is
`1 / ((1 - p) + (p / s))`. Since `p` is unknown, the supported full-path ranges are 1× to 2.27× for
the measured source-set range and 1× to 11.90× for the measured public API range. These are
theoretical upper bounds at `p=1`, not end-to-end results; no whole-analysis or CLI gain is inferred.

The local success gate is identical canonical output in every row, one parse per eligible authored
namespace glob, one layer-universe materialization, a linear explicit-member scan only at `U=32` and
one shared membership index for larger universes, and one pass over actual identity groups before
the wildcard lookups. The largest
source-set (`U=512`) and public API (`W=A=512`) medians must each improve by at least 2×; no other
measured median may regress by more than 10%. Source-set retained resolver heap growth must stay
within 25%, and no measured allocation row may grow by more than 25%. Reject the change on any
canonical mismatch, work-count failure, failure of either large-shape threshold, a repeatable
small/medium regression above 10%, or a memory/allocation breach. The public API per-call retained
heap and process peak memory are not measured, so they are not represented as passing measurements.

## Source-set resolver

| Layers | Glob parses before → after | Candidate checks before → after | Explicit membership entries scanned before → after | Layer key arrays before → after | Median resolver time before → after | Allocated bytes before → after | Approx. retained resolver bytes before → after |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 32 | 128 → 4 | 128 → 128 | 228 → 228 | 9 arrays / 288 entries → 1 / 32 | 0.1566 → 0.0984 ms (1.59×) | 63,272 → 39,128 (−38.2%) | 3,616 → 3,928 (+8.6%) |
| 128 | 512 → 4 | 512 → 512 | 996 → 0 | 9 arrays / 1,152 entries → 1 / 128 | 0.3689 → 0.1947 ms (1.89×) | 253,064 → 156,168 (−38.3%) | 15,856 → 19,648 (+23.9%) |
| 512 | 2,048 → 4 | 2,048 → 2,048 | 4,068 → 0 | 9 arrays / 4,608 entries → 1 / 512 | 1.1794 → 0.5202 ms (2.27×) | 1,026,344 → 636,192 (−38.0%) | 71,008 → 85,696 (+20.7%) |

Glob candidate matching still checks every universe candidate for every authored glob; the change
removes repeated parsing. The resolver materializes the layer universe once in each shape. At `U=32`,
explicit membership uses the small ordered universe directly, avoiding a retained hash set; at
`U=128` and `U=512`, one shared membership index removes repeated universe scans. All three measured
source-set shapes improve, with resolver allocation falling about 38%. Approximate retained resolver
heap growth ranges from 8.6% to 23.9%, within the 25% gate. These values are managed-heap deltas
around a forced collection with the resolver kept alive; they are not process peak-memory
measurements.

## Legacy public API wildcard binding

Every row reports full `PublicApiSnapshotDiffer.Diff` timing and allocation, including required
grouping and canonical ordering; the row isolates the workload shape, not just the binding helper.
Candidate identity groups indexed are `A`; repeated group scans are zero. Baseline scans are `W×A`.

| Wildcards W | Actual identity groups A | Groups scanned before → after | Median full diff before → after | Allocated bytes before → after | Canonical SHA-256 |
|---:|---:|---:|---:|---:|---|
| 32 | 32 | 1,024 → 0 (32 indexed) | 0.2793 → 0.1448 ms (1.93×) | 95,816 → 86,352 (−9.9%) | equal; see raw output |
| 32 | 128 | 4,096 → 0 (128 indexed) | 0.7956 → 0.3073 ms (2.59×) | 220,640 → 219,288 (−0.6%) | equal; see raw output |
| 32 | 512 | 16,384 → 0 (512 indexed) | 2.8455 → 1.1870 ms (2.40×) | 737,936 → 774,488 (+5.0%) | equal; see raw output |
| 128 | 32 | 4,096 → 0 (32 indexed) | 0.7707 → 0.2708 ms (2.85×) | 287,456 → 243,432 (−15.3%) | equal; see raw output |
| 128 | 128 | 16,384 → 0 (128 indexed) | 1.7264 → 0.4894 ms (3.53×) | 386,248 → 350,336 (−9.3%) | equal; see raw output |
| 128 | 512 | 65,536 → 0 (512 indexed) | 5.9024 → 1.0748 ms (5.49×) | 906,000 → 907,992 (+0.2%) | equal; see raw output |
| 512 | 32 | 16,384 → 0 (32 indexed) | 2.7487 → 0.9451 ms (2.91×) | 1,072,016 → 889,752 (−17.0%) | equal; see raw output |
| 512 | 128 | 65,536 → 0 (128 indexed) | 6.0037 → 1.0722 ms (5.60×) | 1,173,264 → 999,112 (−14.8%) | equal; see raw output |
| 512 | 512 | 262,144 → 0 (512 indexed) | 20.7624 → 1.7444 ms (11.90×) | 1,622,504 → 1,449,392 (−10.7%) | equal; see raw output |

Temporary per-call peak retained memory for the public API lookup was not measured; allocation is
reported directly. Twelve canonical hashes across the source-set and public API matrices match
before and after. Tests also cover input reversal, unmatched wildcard removals, multiple actual
assemblies with ordinal-first binding, source selection, and delta output cardinality.

## Reproduction

The before revision does not contain the capture harness or work counters. The retained
[`before-measurement.patch`](evidence/issue-1143/before-measurement.patch) adds only those
measurement hooks and the explicit capture test; its resolver and diff algorithms remain the
pre-optimization implementations. The patch keeps the resolver alive until after the forced-GC
retained-heap read.

Apply the patch in a detached worktree and run the baseline capture:

```powershell
$base = '6d87b8a4f0e3f0e72b967c7d199f1269b2a36210'
$baseline = Join-Path $env:TEMP 'archlinternet-issue1143-before'
$patchPath = (Resolve-Path 'docs/internal/large-solution-benchmarking/evidence/issue-1143/before-measurement.patch').Path
git worktree add --detach $baseline $base
git -C $baseline apply --check $patchPath
git -C $baseline apply $patchPath
Push-Location $baseline
dotnet restore tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj --nologo
$env:ARCH_LINTERNET_BENCHMARK_REVISION = "$base+measurement-harness-before-optimization"
dotnet test tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj -c Release --no-restore `
  --filter "FullyQualifiedName~SourceSetAndPublicApiLookupEvidenceTests.CaptureLookupEvidence" `
  --logger "console;verbosity=detailed" -- NUnit.ExplicitTests=true
Pop-Location
```

For the candidate, set `ARCH_LINTERNET_BENCHMARK_REVISION` to its source commit and run the same
explicit test from the candidate worktree.

```powershell
$env:ARCH_LINTERNET_BENCHMARK_REVISION = '<source-revision-label>'
dotnet test tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj -c Release --no-restore `
  --filter "FullyQualifiedName~SourceSetAndPublicApiLookupEvidenceTests.CaptureLookupEvidence" `
  --logger "console;verbosity=detailed" -- NUnit.ExplicitTests=true
```

The explicit test is excluded from normal test runs. Normal deterministic work and semantic checks
run with the Core test project. The measurement does not include full Core analysis, CLI startup,
process peak memory, or a separately timed lookup-only phase.
