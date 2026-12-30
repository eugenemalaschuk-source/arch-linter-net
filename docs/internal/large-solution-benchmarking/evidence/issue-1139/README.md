# Indexed History task-occurrence evidence (#1139)

Lifecycle role: post-v0.10.0 performance stabilization. This artifact extends the existing #502/#1123 workload catalog and does not create another benchmark authority.

## Baseline and reproducer

The before run uses production revision `92a58f187b47728a0a370658ccd64e59c30973f0` (`origin/main`) and the unmodified `HistoryBottleneckScorer`. Its benchmark harness sources are pinned to PR commit `3bacad79c203941fdbc21652c85692a6f304d48c`, which is compatible with that baseline scorer and predates candidate-only work-counter capture. They rehydrate the existing #1123 `task_commit_occurrences_sparse` and `task_commit_occurrences_overlapping` catalog rows into one `src/shared.cs` scored-file candidate and measure Core-ingestion phase share over a temporary Git history. `before.json` records that its revision came from an environment override and that the baseline worktree was dirty because the benchmark harness files were copied there.

Named dimensions are `C` file-commit occurrences, `T` distinct task keys, `U` distinct TaskKey/file-commit postings, `P=T(T-1)/2` candidate pairs, `I` emitted exclusive commit IDs, and `R` emitted provenance records. `pair-evidence bytes` is a deterministic compact projection that includes every pair, exclusive commit ID, provenance record, exact interval/gap, temporal value, and final score; it is an output-size indicator, not the complete History CLI report size.

Before implementation, the source model was:

```text
baseline full-history commit entries = 2 * C * P
candidate posting entries            = sum over keys k of frequency(k) * (T - 1)
sparse single-task case              = U + T * (T - 1) posting/index work, plus I and R output materialization
```

`BaselineFullHistoryCommitEntriesPerRun` and `IndexedPairListEntriesByPostingLengthModel` in the JSON are analytical counts. The candidate capture also records `PairOccurrenceEntriesExamined`, `IndexedTaskOccurrences`, `ExclusiveCommitIdRecords`, and `ProvenanceRecords` from a separate focused run of the production builder with work counters enabled. The deterministic counter tests assert the sparse exact count and the upper bound for every catalog shape. Those counters run outside the scorer timing samples.

For `T=C=1000`, that is 999,000,000 baseline file-commit entries versus 1,000 indexed postings and 999,000 pair-list entries, plus the required output of 999,000 IDs and 999,000 provenance records. Dense overlap has no output-independent linear bound.

### Pre-implementation expected-effect gate

- **Success:** at `T=1000`, candidate evidence visits exactly 999,000 posting entries, preserves the evidence SHA-256, and reduces median scorer time by at least 2×. At `T=100` and each overlap shape, require no repeatable median slowdown above 10% and no allocation increase above 25%.
- **Kill:** reject on any evidence mismatch, pair-list operand visits above `2*(T-1)*U` (with exactly `2*choose(T,2)` visits required for the sparse case), less than 2× median scorer improvement at `T=1000`, or repeatable small/overlap resource regression past those thresholds.
- **Expected end-to-end bound:** the full Core ingestion phase is measured on a real temporary Git history with 1000 task commits. Before the change, the direct scorer is 98.37% of full Core ingestion; the Amdahl maximum if scorer time were eliminated is 61.34×. Using the measured 6.49× scorer improvement gives a 5.96× projected Core-ingestion speedup. CLI process startup and report rendering are outside this timed boundary, so 5.96× is an upper bound for the complete CLI and no actual CLI speedup is claimed.
- **Memory boundary:** allocation and approximate managed-heap delta are measured. Process peak working set and retained index-only bytes are not measured.

### Environment

Captured in `before.json`: .NET 10.0.16, Windows 10.0.26300, x64, 16 logical processors, Release. Each shape has one unreported warmup and three measured scorer calls. The timer and `GC.GetAllocatedBytesForCurrentThread` boundary includes `HistoryBottleneckScorer.Score` only. Pair-evidence serialization and hashing happen after the timer. Approximate heap delta forces collection before and after scoring while retaining the returned analysis.

### Baseline results

| Workload | `C/T/U` | `P` | Full-history entries | Posting-list model | Independent pairs | `I` / `R` | Evidence bytes | Scorer median | Allocated bytes | Retained heap delta |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| sparse small | 100 / 100 / 100 | 4,950 | 990,000 | 9,900 | 4,950 | 9,900 / 9,900 | 3,590,619 | 12.76 ms | 11,342,520 | 2,272,760 |
| sparse medium | 500 / 500 / 500 | 124,750 | 124,750,000 | 249,500 | 124,750 | 249,500 / 249,500 | 91,430,819 | 884.82 ms | 283,731,296 | 56,923,104 |
| sparse large | 1,000 / 1,000 / 1,000 | 499,500 | 999,000,000 | 999,000 | 499,500 | 999,000 / 999,000 | 366,608,068 | 6,101.88 ms | 1,135,670,232 | 227,965,136 |
| overlap small | 50 / 100 / 200 | 4,950 | 495,000 | 19,800 | 4,900 | 19,200 / 19,200 | 5,388,914 | 12.95 ms | 14,027,776 | 2,714,832 |
| overlap medium | 100 / 250 / 500 | 31,125 | 6,225,000 | 124,500 | 30,925 | 122,494 / 122,494 | 34,404,570 | 138.94 ms | 88,404,944 | 17,015,568 |
| overlap large | 200 / 500 / 1,000 | 124,750 | 49,900,000 | 499,000 | 124,350 | 494,894 / 494,894 | 139,266,190 | 878.76 ms | 355,836,424 | 68,576,528 |

All three scorer samples per workload have the same canonical pair-evidence digest. The exact raw samples, dimensions, catalog input hashes, environment and run metadata are in [before.json](before.json).

## Candidate comparison

The after run uses the same harness, catalog rows, derived single-file mapping, sample count, environment, scorer timer, output projection, and canonical digest check. The harness records the resolved source revision, whether it came from an environment override, and whether the checkout was dirty before writing the output JSON. For the candidate capture, use the candidate `HEAD` with no revision override and a clean checkout; the output file becomes modified as the test writes it. The candidate source SHA-256 is `71220a03b936dbb77cf9bf561b4316dc1383620341bcf912ad7580366b55a5b7`; both raw files record their respective scorer source hashes.

| Workload | Baseline full-scan model | Measured candidate pair-entry visits | Scorer median, before → after | Local speedup | Allocated bytes, before → after | Retained heap delta, before → after | Evidence bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| sparse small | 990,000 | 9,900 | 12.76 → 13.23 ms | 0.96× | 11,342,520 → 9,931,632 | 2,272,760 → 2,277,848 | 3,590,619 |
| sparse medium | 124,750,000 | 249,500 | 884.82 → 263.79 ms | 3.35× | 283,731,296 → 247,876,808 | 56,923,104 → 56,932,104 | 91,430,819 |
| sparse large | 999,000,000 | 999,000 | 6,101.88 → 1,479.37 ms | 4.12× | 1,135,670,232 → 991,963,192 | 227,965,136 → 227,968,760 | 366,608,068 |
| overlap small | 495,000 | 20,184 | 12.95 → 12.69 ms | 1.02× | 14,027,776 → 12,539,288 | 2,714,832 → 2,695,248 | 5,388,914 |
| overlap medium | 6,225,000 | 125,964 | 138.94 → 111.38 ms | 1.25× | 88,404,944 → 78,982,352 | 17,015,568 → 17,018,400 | 34,404,570 |
| overlap large | 49,900,000 | 501,964 | 878.76 → 493.12 ms | 1.78× | 355,836,424 → 317,993,184 | 68,576,528 → 68,556,416 | 139,266,190 |

The measured candidate pair-entry counts in this table match `PairOccurrenceEntriesExamined` in `after.json`. The production counter records occurrence operands read while comparing the two sorted posting lists. Exclusive tails are accounted through the separately recorded materialized ID and provenance counts. In the sparse matrix it exactly matches `T(T-1)`; the overlap matrix remains within `2*(T-1)*U` and retains its actual emitted output counts. The baseline column is the legacy full-scan model, not an instrumented baseline run.

The measured large sparse shape clears the pre-implementation 2× success gate at 4.12×. All six canonical pair-evidence SHA-256 values match byte-for-byte, and all overlap shapes also improved. Allocations fell by 10.6–12.7%; approximate retained-heap deltas stayed within measurement noise. Pair evidence remains output-heavy: the 1000-key case emits 999,000 exclusive IDs and 999,000 provenance records, with a 366,608,068-byte compact evidence projection. That output cost explains why the scorer still takes 1.48 seconds after removing the full-history scans.

The full-Core phase-share run uses the same sparse 1000-task shape in a real temporary Git repository. The baseline full `HistoryIngestionService.Ingest` median is 9,558.01 ms; the `scoring` phase is 9,422.63 ms, and a direct scorer pass on the same canonical input is 9,402.20 ms. The direct scorer is 99.78% of scoring and 98.37% of full Core ingestion. After indexing, the full-ingestion median is 1,651.14 ms and the direct scorer median is 1,449.01 ms. The direct scorer improved 6.49× on this real-Git shape; the measured full Core ingestion improved 5.79×. Amdahl projection from baseline phase share and direct scorer improvement is 5.96×, above the observed full-ingestion result because the unoptimized Core remainder and environment-sensitive samples differ between runs. The candidate scorer is 94.82% of scoring and 87.76% of full Core ingestion. Eliminating scorer time entirely would cap the baseline Core-ingestion speedup at 61.34×; eliminating it from the candidate would cap further speedup at 8.17×. CLI startup and report rendering are outside this boundary, so the 5.96× projection is an upper bound for the complete CLI rather than a whole-command measurement.

The explicitly co-labelled correctness fixture uses 8 commits and 6 task keys: 48 postings, 240 pair-entry reads, no independent pairs, and zero exclusive ID/provenance records. It confirms shared commits are excluded. It is not a timing sample and illustrates why dense co-labeling has no output-independent linear guarantee.

The expected local work reduction, phase-share measurement, and success criteria were recorded before changing the algorithm in `before.json`. Process peak working set and index-only retained bytes remain not measured. The raw candidate samples and canonical hashes are in [after.json](after.json).

## Reproduction

From a checkout containing this evidence and the benchmark harness, run the focused fixture identity check:

```powershell
make restore
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~HistoryBottleneckScorerBenchmarkHarness.CatalogTaskOccurrenceShapes_RehydrateToStableSingleFileEvidence"
```

To reproduce the before samples, add a detached worktree at the baseline revision, copy the checked-in harness into its Core test project, restore, then run:

```powershell
$baseline = 'C:/temp/arch-linter-issue-1139-before'
git worktree add --detach $baseline 92a58f187b47728a0a370658ccd64e59c30973f0
git show '3bacad79c203941fdbc21652c85692a6f304d48c:tests/ArchLinterNet.Core.Tests/Benchmarking/HistoryBottleneckScorerBenchmarkHarness.cs' | Set-Content -LiteralPath "$baseline/tests/ArchLinterNet.Core.Tests/Benchmarking/HistoryBottleneckScorerBenchmarkHarness.cs" -Encoding utf8
git show '3bacad79c203941fdbc21652c85692a6f304d48c:tests/ArchLinterNet.Core.Tests/Benchmarking/HistoryBottleneckScorerPhaseShareHarness.cs' | Set-Content -LiteralPath "$baseline/tests/ArchLinterNet.Core.Tests/Benchmarking/HistoryBottleneckScorerPhaseShareHarness.cs" -Encoding utf8
Set-Location $baseline
make restore
$env:ARCH_LINTERNET_BOTTLENECK_CAPTURE_STAGE = 'before'
$env:ARCH_LINTERNET_BENCHMARK_REVISION = '92a58f187b47728a0a370658ccd64e59c30973f0'
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~HistoryBottleneckScorerBenchmarkHarness.CaptureScorerEvidence" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=All
```

The explicit test writes raw samples to `docs/internal/large-solution-benchmarking/evidence/issue-1139/before.json` or `after.json` according to `ARCH_LINTERNET_BOTTLENECK_CAPTURE_STAGE`.

To reproduce the candidate samples from a clean checkout of the candidate revision, use the same explicit capture test and clear the baseline revision override:

```powershell
$env:ARCH_LINTERNET_BOTTLENECK_CAPTURE_STAGE = 'after'
Remove-Item Env:ARCH_LINTERNET_BENCHMARK_REVISION -ErrorAction SilentlyContinue
git status --short --untracked-files=all
git rev-parse HEAD
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~HistoryBottleneckScorerBenchmarkHarness.CaptureScorerEvidence" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=All
```

The status command should be empty before the capture starts. The evidence records `sourceRevisionWasOverridden: false` and `checkoutWasDirty: false` before writing `after.json`.
