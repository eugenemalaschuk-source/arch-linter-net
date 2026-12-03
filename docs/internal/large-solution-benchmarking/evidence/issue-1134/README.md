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
  counts are exactly `Y` index scans, `C` bucket lookups, `B` metadata visits, and zero per-contract
  full-map probes; the largest workload improves the direct binding median by at least 1.25×; and
  extra retained bytes stay below one baseline binding's allocated bytes and scale with contract-owned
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
| Small (`P=2`) | `4 / 54 / 25` | 216 | 83 | 0.2328 → 0.1289 / 0.1258 ms (1.81× / 1.85×) | 46,232 → 31,360 / 31,360 | 840 |
| Medium (`P=8`) | `11 / 102 / 67` | 1,122 | 180 | 0.2791 → 0.2374 / 0.1752 ms (1.18× / 1.59×) | 115,776 → 37,424 / 43,856 | 1,960 |
| Large (`P=32`) | `35 / 270 / 211` | 9,450 | 516 | 0.9630 → 0.2917 / 0.2948 ms (3.30× / 3.27×) | 692,152 → 69,224 / 89,480 (90% / 87% lower) | 5,400 |

The largest shape passed the pre-implementation gate in both after captures. Its direct binding
allocated 602,672–622,928 fewer bytes per invocation (87–90% lower); the additional retained bucket
storage was 5,400 bytes, below 1% of that allocation reduction. At fixed contract counts, increasing
`P` and unrelated `Y` did not materially change measured bucket retention: `C=4` measured 840–864
bytes, `C=11` stayed at 1,960 bytes, and `C=35` stayed at 5,400 bytes.

The deterministic path work fell 18.3× on the largest shape, while wall-clock binding improved
3.27–3.30×. The smaller timing gain is expected: the operation count removes only the repeated path
comparisons; contract reflection, family mapping, owner binding, and other fixed work remain. The
measured phase share and local speedup imply a 1.029× policy-load estimate, within the 1.043×
complete-removal ceiling.

Small and medium timing rows varied between captures. For example, `C=11`, `P=2` measured 0.1799 ms
in one run and 0.4826 ms in the other, against a 0.2405 ms baseline; `C=11`, `P=8` measured 0.2374
and 0.1752 ms against a 0.2791 ms baseline. The largest workload remained consistently faster
across both captures. Keep the deterministic work count as the durable gate and treat these small
timing differences as environment-dependent.

Peak process memory is unavailable. Retained managed memory is an approximate full-GC heap delta
while the index is held, compared with the same measurement before the bucket table was added.

## Reproduction

At the base revision, apply the instrumentation-only patch and run the explicit baseline capture:

```powershell
git apply --check --ignore-space-change --unidiff-zero docs/internal/large-solution-benchmarking/evidence/issue-1134/before-measurement.patch
git apply --ignore-space-change --unidiff-zero docs/internal/large-solution-benchmarking/evidence/issue-1134/before-measurement.patch
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureLinearContractMetadataBindingBaseline" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
```

With the indexed implementation checked out, run either after capture with:

```powershell
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureIndexedContractMetadataBindingEffect" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
```

The explicit measurements reuse `BenchmarkWorkloadGenerator` and
`BenchmarkFixtureMaterializer` from the #502/#1123 harness. Normal tests verify the same work counts
and provenance parity without timing assertions.
