# Audited hot-path coverage and evidence (#1123)

Updated: 2026-11-15. Lifecycle role: post-v0.10.0 stabilization. This file extends the existing
#502 harness and `benchmark-evidence/v1` envelope; it is not a second benchmark authority.

## Scope and baseline

The implementation base is `a293f874` (verified `origin/main` when the issue branch was created).
The audit's historical baseline is `d74b4422c21707b1afea5e79fbdd5952597b671f` from 2026-10-31.
Historical #655 values and dispositions are retained in
[`deferred-hot-path-analysis-evidence.md`](../deferred-hot-path-analysis-evidence.md). Its graph
rows do not execute cycle or acyclic-sibling contracts; the dated interpretation correction is
appended there.

The workload manifest now has independent project, source, type, contract, ignore, metric, and
report-rule dimensions. Executable same-project type-reference graphs include dense DAG, layered
DAG, and strongly connected components with an acyclic tail. Project-reference SCCs remain
structural-only and fail closed. Workload identities are content-derived and default workloads
retain their prior identity.

## Measurement boundary

`benchmark-evidence/v1` accepts optional fixed-key work counters and timer boundary fields. Existing
artifacts remain readable and serialize without those optional properties when they are absent.
New observations do not change `analysis-profile/v1`.

Timer intervals are independent observations: fixture materialization, restore/build, process host
startup/shutdown, CLI process, Core analysis session, result publication, and total end-to-end. They
may overlap; no phase is inferred by subtracting one interval from another. If a timer, allocation,
or retained-memory measurement is unavailable, its status and reason are required. Instrumentation
overhead compares observer-disabled and observer-enabled Core analysis and also records whether
canonical results match.

Provenance fields are source revision, runtime, OS, architecture, runner identity, tool identity,
workload identity, and (when collected) a SHA-256 of materialized source/configuration inputs.
Compiled audit samples separately retain the exact DLL inventory and SHA-256 values captured from
the PE bytes loaded by Core. Public API snapshots and the analysis-profile schema are unchanged.

## Commands

Deterministic contract and schema checks:

```sh
dotnet test tests/ArchLinterNet.Core.Tests --no-restore --filter "FullyQualifiedName~BenchmarkAudit|FullyQualifiedName~BenchmarkHistoryWorkloadCatalogTests"
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~BenchmarkAuditMatrixTests" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
```

The second command explicitly runs the environment-sensitive repeated matrix and writes one
schema-validated evidence document per #1123 Core workload. It is excluded from normal tests and
acceptance. Each workload records restore/build separately, then repeats warm observer-disabled
and observer-enabled analysis pairs in sequential and bounded Core parallel modes. The harness is
in-process, so cold process startup, CLI time, and process-attributed peak retained memory are
not measured; their evidence statuses carry reasons. No cache hit is claimed.

## Baseline, expected effect, and disposition ledger

The change is a coverage repair. It claims no product speedup. Each implementing task owns its
before/after artifact and must fill every field in this ledger; `not measured` is an explicit state,
not an inferred zero.

| Owner | Reproducer and scale | Current work baseline / phase share | Expected local and end-to-end effect | Allocation / retained-memory trade-off | Canonical result check | Post-change result / disposition |
|---|---|---|---|---|---|---|
| #1123 cycle and analysis instrumentation | `synthetic-audit-dense-dag-*`, `synthetic-audit-layered-dag-*`, and `synthetic-audit-scc-tail-*`; 4/8/12 layers, plus three sizes for each independent audit dimension | Deterministic checker and observer counters are asserted by focused tests. Direct Core phase and work counters are retained in the matrix; CLI cold-start phase share is not measured by the in-process runner. | Coverage repair only; no product speedup claimed. Success requires deterministic inputs, actual checker invocation, observer parity, and schema-valid output. Kill criterion: do not retain the observer/evidence path if it changes canonical output or the input identity is not reproducible. | Analysis allocations are retained per sample. Peak retained/process memory is unavailable with an explicit reason. | Canonical results, source/configuration identities, and loaded-DLL inventories match across paired samples; SARIF output hashes are retained for report-scale workloads. | See [issue-1123 evidence matrix](evidence/issue-1123/README.md); historical #655 data remains unchanged. |
| #1124 cycle-enumeration implementation | See [cycle-enumeration evidence](issue-1124-cycle-enumeration-evidence.md) | Existing issue artifact records direct cycle-recorder operation counts; it is not a CLI end-to-end baseline. | Optimize only the measured recorder path; end-to-end bound must use the measured phase share. | See the issue artifact; retained memory is reported separately from required output storage. | Candidate order and diagnostic identity are compared in that artifact. | Implementation evidence remains owned by #1124. |
| #1125 cycle baseline candidate | See [cycle baseline candidate evidence](issue-1125-cycle-baseline-candidate-evidence.md) | Existing issue artifact retains the current candidate baseline and deterministic graph work. | Candidate review only; no effect is attributed to #1123. | See the issue artifact. | Full candidate identity is checked in that artifact. | Implementation evidence remains owned by #1125. |
| #1131 source-file ownership | Explicit source traversal fixture; independently scaled `P=2/8/24` ownership entries and `F=8/32/96` files at path depth 4 | Base `ed3e70a887b6cd692b299d5f2e33d8046a9e9f75`: no-exact-match path performs `2FP` entry examinations; at `P=24,F=96`, resolver share is 18.22% of source-scan time. | Replace per-file full-entry scans and candidate sort with `P` index registrations plus exact and path-depth probes. Largest indexed phase measured 0.1049 ms, below the best baseline resolver sample (`0.6634 ms`); owner phase share fell to 3.94%. Whole-scan medians were 3.6657 ms in the baseline batch and 2.6308 ms in the candidate batch; they remain descriptive synthetic measurements, not CLI timings. | Baseline resolver allocates 1,112 bytes/file; candidate lookup uses about 180.83 bytes/file. Approximate retained index memory was 680 / 2,232 / 4,904 bytes at P=2/8/24, unchanged across F for each P. | Actual canonical source-fact hashes match; exact/nested/ambiguous ownership cases and generated-file early exclusion pass. | See [source-file ownership evidence](issue-1131-source-file-ownership-evidence.md); its reproducible patch and raw results are retained. |
| #1136 indexed SARIF rule registration | Mixed-source renderer fixture; `F=128/512/2,048` and independently varied `R=4/128/512/2,048` | At `F=2,048`, `R=2,048`, baseline scans examined 1,965,312 descriptor IDs; the candidate performs 512 seed insertions, 1,536 registrations, and 512 indexed-result remaps. Rule-registration and whole-CLI phase shares are not measured. | At the largest all-distinct shape, direct renderer median fell from 472.112 to 181.258 ms (−61.6%). Same-rule timing ranges overlap; this is a renderer result, not a whole-CLI speedup. | Largest-shape rendering allocations fell from 219,820,352 to 66,508,160 bytes (−69.7%); same-rule allocations rose 1.8–1.9%. Peak process memory and registry-only retained bytes are not measured. | All eight canonical result digests match; emitted indexes, descriptor collisions, and seeded duplicate/ID-less entries are checked. | See [issue-1136 SARIF rule-registration evidence](issue-1136-sarif-rule-registration-evidence.md) and its retained baseline/candidate raw samples. |
| #1137 CEL environment identity reuse | Existing CEL BenchmarkDotNet suite; fixed five-member catalogs at `S=1/4/16`; warm builder, full context, real `CompilePredicate`, cold environment, and cold first-use context/evaluation | Production base `e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d`: each context and compilation key prepared `O(S log S + L)` identity; baseline warm builder allocation reached 10.20 KB/op at S=16. The builder/full-context timing share was 34.1% / 38.9% / 67.2% by S, with wide ShortRun uncertainty. | Prepare one identity after environment catalog freeze; reuse for Q contexts and K compile keys. Pre-change Amdahl projections for full context were 1.48x / 1.61x / 3.00x from ShortRun means; timing is directional, not a CLI gain claim. | Warm builder allocation is flat at 128 B/op and warm full context at 1.49 KB/op; real compile path is flat at 4.75 KB/op. Cold environment adds one identity allocation per environment. Retained/peak heap bytes are not measured; no static cache exists. | Exact identity bytes, context/key reference reuse, schema-only builder behavior, catalog isolation, concurrent context creation, and selector integration suites pass. | See [CEL environment identity evidence](evidence/issue-1137/README.md) and its before/after BDN CSVs. ShortRun timing variance exceeds the phase-share model; allocation and semantic checks establish the effect. |
| #1138 sparse/dense line churn | Three line-count sizes; sparse and dense edit regimes | Not measured in this change; the owning task records exact LCS work and phase share. | Exact sparse-edit work reduction; dense fallback stays exact. | Allocation and peak-retained-memory values: not measured until the owning matrix runs. | Additions/deletions and canonical evidence must match the exact baseline. | Owned by #1138. |
| #1139 task-to-commit occurrences | #1123 sparse and overlapping catalog rows, each rehydrated as one scored file; `T=C=U=100/500/1000` sparse plus `T=100/250/500` overlapping | At sparse `T=1000`, source baseline scans 999,000,000 file-commit entries; the indexed builder examines 999,000 posting entries. Overlap counters and emitted evidence are recorded separately. | Large sparse scorer median improved 4.12×; overlap medians improved 1.02–1.78×. In a real temporary Git history, scorer was 98.37% of baseline full Core ingestion; measured full Core ingestion improved 5.79×. The 5.96× Amdahl projection is only an upper bound because CLI startup and report rendering are not measured. | Allocations fell 10.6–12.7%; pair output reaches 366,608,068 bytes at the large sparse shape. Approximate retained heap and process peak boundaries are recorded separately. | All six canonical pair-evidence SHA-256 values match. Deterministic work counters cover sparse, overlap, and co-labelled shapes. | See [#1139 indexed task-occurrence evidence](evidence/issue-1139/README.md) and its before/after raw samples. |
| #1140 co-change components | Three edge counts; disconnected and dense components | Not measured in this change; count edge assignments and examinations. | Single-pass component edge assignment plus existing required sorting. | Dense component allocations and retained graph memory: not measured until the owning matrix runs. | Canonical clusters, edge membership, cohorts, and scores must match. | Owned by #1140. |
| #1141 ancestry queries | Three long-rename-chain and merged-DAG sizes, including reachable history outside the selected range | Not measured here; count distinct endpoints, visited ancestors, retained entries, and queries. | Apply the owner’s memory/headroom gate before selecting an exact strategy. | Allocation and peak retained memory are not measured until the owner runs the matrix. | Exact lineage/lifecycle decisions must match. | Owned by #1141; evidence-gated. |
| #1142 layer membership | Independent type/layer/request dimensions T/L/Q at three sizes | Historical #655 reports a small phase share for its old workload; the current phase share and membership probes are not measured here. | Cache only if the current repeated work is material and retained-memory cost fits the owner’s gate. | Cold setup and retained session state are not measured until its matrix runs. | Contextual CEL answers and ordered layer selection must match. | Owned by #1142; no change is presumed. |
| #1143 source-set and legacy API lookups | Layer universe `U=32/128/512`, 4 globs and 8 members; wildcard/actual identity `W×A`, each independently 32/128/512 | Source-set baseline reparses `G×U` and scans member membership `M×U`; legacy binding scans `W×A` actual identity groups. Candidate parses `G`, indexes one layer universe, and indexes actual identity groups once before `W` lookups. Full-path phase shares are not measured. | Synthetic direct resolver median improved 1.15–2.19×. Full public API diff improved 1.57–10.01×. No whole-analysis or CLI gain is inferred. | Source-set allocation fell 37.8–38.8%; approximate retained resolver heap rose 10.1–20.7% in these fixtures. API allocation moved −16.7% to +5.0%; temporary per-call peak retained memory was not measured. | All 12 canonical SHA-256 values match. Deterministic work counters and semantic cases cover ordering, unmatched wildcards, and ordinal-first assembly selection. | See [#1143 source-set and public API lookup evidence](issue-1143-source-set-and-public-api-lookup-evidence.md) and its retained raw before/after output. |

## Rerun protocol

For a before/after comparison, use the same workload identity, materialized-input digest, loaded-DLL
inventory, command, cache/prepared-state mode, parallel mode, runtime, runner, and output checksum
algorithm. Retain raw samples and analysis profiles. Use at least three sizes for each adopted family, repeat samples,
and separate cold and warm modes where the path supports both. Any material variance from a task's
expected-effect contract is explained in that task's evidence before the optimization is accepted.

No current .NET timing, allocation, peak-memory, cache-hit, or process-startup result is copied from
the source-level audit or historical #655 report.
