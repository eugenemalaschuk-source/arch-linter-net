# Issue #1134 contract provenance owner-index evidence

Captured on 2026-12-03 against base revision `e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d`.
The host was Windows 10.0.19045 x64 with .NET 10.0.15 and 6 reported processors. The baseline uses
the unchanged linear binding algorithm plus optional work counters; its exact instrumentation patch
is [before-measurement.patch](before-measurement.patch) (SHA-256
`617bd4ce88aa21089b231db76ac745c09c83bccc757206d354fe26eca66e2562`).

The indexed runs use the same generator and workload identities. Their source files are identified
by the SHA-256 values recorded in [after.json](after.json). The two after captures are retained as
[after-run-1.json](after-run-1.json) and [after.json](after.json).

## Pre-implementation effect contract

- **Dimensions:** requested strict contracts `1 / 8 / 32` and generated projects `2 / 8 / 32`,
  varied independently. The final document binds `C = 4 / 11 / 35` contracts because the shared
  fixture also includes two strict-layer contracts and one layout contract. Project count increases
  unrelated policy nodes; at fixed `C`, provenance nodes `Y` grow from `54` to `84`, `96` to `126`,
  and `240` to `270`.
- **Current model:** `C × Y` path probes, plus updates to the `B` nodes actually owned by contracts.
- **Target model:** one map pass and path-segment processing, one owner-bucket lookup per contract,
  and `B` metadata updates: `Y + C + B` entry work, plus path characters and required encounter
  ordering. No process-global cache.
- **Success gate:** all provenance-node fields and encounter ordering remain identical; deterministic
  counts are exactly `Y` full-map entries scanned while building buckets, `C` bucket lookups, and `B`
  metadata visits; source-level regression coverage keeps full-map enumeration out of per-contract
  binding; the largest workload improves the direct binding median by at least 1.25×; and extra
  retained bytes stay below one baseline binding's allocated bytes and scale with contract-owned
  entries rather than unrelated `Y` growth.
- **Kill gate:** any provenance mismatch, any full-map scan per contract, failure to reach the largest
  workload timing threshold, or index retention above the measured baseline allocation for that
  workload.
- **End-to-end limit:** on the largest baseline shape, binding was 4.09% of policy-load time. Even
  eliminating all binding work would cap policy-load gain at 1.043×. Whole analysis/CLI phase share
  was not measured, so no whole-command speedup is claimed.

## Work and resource results

`before.json` and the after files contain five direct binding samples, five policy-load samples,
managed allocations, approximate retained managed bytes, work counts, environment identity, and a
SHA-256 over every provenance node field. The direct binding timer includes provenance-index
construction and `Bind`; policy-load timing uses `ArchitecturePolicyDocumentLoader.Load`.

| Shape | `C / Y / B` | Old path probes | New `Y + C + B` | Binding median before → after captures | Allocated bytes before → after captures | Added retained bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Small (`P=2`) | `4 / 54 / 25` | 216 | 83 | 0.2328 → 0.1660 / 0.1293 ms (1.40× / 1.80×) | 46,232 → 31,360 / 31,360 | 840 |
| Medium (`P=8`) | `11 / 102 / 67` | 1,122 | 180 | 0.2791 → 0.2753 / 0.1976 ms (1.01× / 1.41×) | 115,776 → 37,424 / 43,856 | 1,960 |
| Large (`P=32`) | `35 / 270 / 211` | 9,450 | 516 | 0.9630 → 0.3282 / 0.2780 ms (2.93× / 3.46×) | 692,152 → 69,224 / 69,224 (90% lower) | 5,400 |

The largest shape passed the pre-implementation gate in both after captures. Its direct binding
allocated 622,928 fewer bytes per invocation (90% lower); the additional retained bucket storage
was 5,400 bytes, below 1% of that allocation reduction. At fixed contract counts, increasing `P`
and unrelated `Y` did not materially change measured bucket retention: `C=4` measured 840–888
bytes, `C=11` stayed at 1,960 bytes, and `C=35` stayed at 5,400 bytes.

The deterministic path work fell 18.3× on the largest shape, while wall-clock binding improved
2.93–3.46×. The smaller timing gain is expected: the operation count removes only the repeated path
comparisons; contract reflection, family mapping, owner binding, and other fixed work remain. The
measured phase share and local speedup imply a 1.028–1.030× policy-load estimate, within the 1.043×
complete-removal ceiling.

Small and medium timing rows varied between captures. For example, `C=11`, `P=8` measured 0.2753
and 0.1976 ms against a 0.2791 ms baseline, while `C=4`, `P=8` measured 0.1717 and 0.1329 ms
against a 0.1403 ms baseline. The largest workload remained faster across both captures. Keep the
deterministic work count as the durable gate and treat these small timing differences as
environment-dependent.

Peak process memory is unavailable. Retained managed memory is an approximate full-GC heap delta
while the index is held, compared with the same measurement before the bucket table was added.

## Reproduction

The instrumentation-only patch is added by this PR, so it is not present at the base revision.
Start from the PR-head checkout, create a clean detached baseline worktree, and copy the patch from
the PR checkout into it before applying:

```powershell
$repoRoot = (git rev-parse --show-toplevel).Trim()
$baselineRevision = 'e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d'
$baselineRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('arch-linter-net-issue-1134-baseline-' + [guid]::NewGuid().ToString('N'))
$patchSource = Join-Path $repoRoot 'docs/internal/large-solution-benchmarking/evidence/issue-1134/before-measurement.patch'
$evidenceRelative = 'docs/internal/large-solution-benchmarking/evidence/issue-1134'
$baselineEvidence = Join-Path $baselineRoot $evidenceRelative
git worktree add --detach $baselineRoot $baselineRevision
Copy-Item -LiteralPath $patchSource -Destination (Join-Path $baselineRoot 'before-measurement.patch')
Push-Location $baselineRoot
git apply --check --ignore-space-change --unidiff-zero before-measurement.patch
git apply --ignore-space-change --unidiff-zero before-measurement.patch
make restore
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureLinearContractMetadataBindingBaseline" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
Pop-Location
Copy-Item -LiteralPath (Join-Path $baselineEvidence 'before.json') -Destination (Join-Path $repoRoot $evidenceRelative 'before.json')
git worktree remove --force $baselineRoot
```

With the indexed implementation still checked out in the original worktree, run the after capture
against the transferred baseline file:

```powershell
Push-Location $repoRoot
make restore
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureIndexedContractMetadataBindingEffect" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
Pop-Location
```

The explicit measurements reuse `BenchmarkWorkloadGenerator` and
`BenchmarkFixtureMaterializer` from the #502/#1123 harness. Normal tests verify the same work counts
and an independent linear-reference provenance snapshot without timing assertions. A source-level
guard confines full-map enumeration to the instrumented bucket-build pass. `make restore` is shown
for both worktrees because the capture commands use `--no-restore`; it may be omitted only when that
worktree already has valid restored assets for the solution.
