# Issue #1128: Indexed baseline comparison and lifecycle evidence

## Scope and pre-change effect baseline

Issue #1128 removes repeated scans in four operation-local paths. This is behavior-preserving
performance stabilization for the maintenance line and is intended for the future v0.10.2 patch
candidate. It does not change the baseline format, lifecycle rules, public API, or release metadata.

The implementation base is `3360a3ef1d6c327f7110c467cd41357b1f0ed94c`. The pre-change matrix was
captured before the production algorithms changed, using that revision plus measurement-only work
counters and the explicit harness added for this issue. The production comparison, migration,
waiver-lifecycle, and applicability-projector algorithms remained unchanged for that run.

Dimensions are independent: `B` is baseline entries, `F` is candidate findings, `W` is waiver
occurrences, `U` is unmatched rows, and `C` is owner contract descriptors. Compare and migration
vary `B=32/128/512` with `F=128`, then `F=64/256/1024` with `B=16`. Waiver lifecycle varies
`W=32/128/512` with `U=128`, then `U=64/256/1024` with `W=16`. Applicability projection varies
`C=32/128/512` with `F=128`, then `F=64/256/1024` with `C=16`.

The old compare and migration paths scan `B*F` candidates. Compare also scans the candidate list
once for every one of the 68 contract groups in the `all` workload (`68*F`) while finding new
entries. Waiver lifecycle checks up to `W*U` unmatched rows. Applicability projection checks up to
`F*C` owner descriptors. The indexed expected work is `F` candidate insertions plus `B` lookups
(and all `B*F` returned matches where ambiguity requires them), `W+U` waiver-key work, and `C+F`
owner work. Compare's new-candidate pass visits only candidates in the current group. Required
output construction and sorting remain in the measured paths.

Before/after direct timings use the same generated input shapes and five warmed Release samples.
Each operation is timed separately; canonical hashing is outside the timed interval. Allocation is
measured with `GC.GetAllocatedBytesForCurrentThread`. The environment was .NET SDK 10.0.402,
runtime .NET 10.0.15, Windows 10.0.19045 x64, with 6 reported processors. The before run records
source `3360a3ef1d6c327f7110c467cd41357b1f0ed94c+work-instrumentation`; the indexed run is exact
commit `7e1127c665fda383cddd2c090c4f5e63a6d5e6ed`.

No isolated integrated-analysis phase reports compare, migration, waiver-lifecycle, or applicability
projection share. Phase share, retained managed memory, and peak process memory are therefore not
measured. The end-to-end Amdahl bound is `1 / ((1-p) + p/s)` for local phase speedup `s`, but `p`
is unknown here, so no numerical whole-product speedup is claimed.

## Decision gate

The hard success conditions are exact canonical report parity, exact migration multiplicities, and
deterministic evidence that repeated scan factors are gone. The timing guard is at least 1.2x faster
at the largest `B`, `W`, and `C` points, no tested shape more than 2x slower, and no tested shape
allocating more than 3x its pre-change bytes. A semantic/work mismatch, a timing regression beyond
that guard, or an allocation increase beyond that guard rejects the implementation for redesign.
These are local operation-level criteria; they do not imply end-to-end product acceleration.

## Before/after direct results

`Speedup` is pre-change median divided by indexed median; values below `1.00x` mean the indexed
sample was slower. Allocation is shown as pre-change bytes to indexed bytes.

| Operation | Varied axis | Fixed / point | Before ms | Indexed ms | Speedup | Allocated bytes before → indexed |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Compare v3 | B | F=128, B=32 | 1.1622 | 0.5707 | 2.04x | 915,424 → 437,712 |
| Compare v3 | B | F=128, B=128 | 3.5765 | 0.7623 | 4.69x | 2,645,776 → 686,592 |
| Compare v3 | B | F=128, B=512 | 8.1172 | 1.5931 | 5.10x | 9,567,040 → 1,681,968 |
| Compare v3 | F | B=16, F=64 | 0.3993 | 0.3654 | 1.09x | 363,976 → 247,688 |
| Compare v3 | F | B=16, F=256 | 1.2829 | 0.7268 | 1.77x | 1,152,712 → 693,224 |
| Compare v3 | F | B=16, F=1,024 | 3.5353 | 1.9615 | 1.80x | 4,305,352 → 2,475,080 |
| Migrate v1 | B | F=128, B=32 | 0.1791 | 0.1313 | 1.36x | 49,792 → 12,592 |
| Migrate v1 | B | F=128, B=128 | 0.5761 | 0.1577 | 3.65x | 178,096 → 21,088 |
| Migrate v1 | B | F=128, B=512 | 2.2644 | 0.2614 | 8.66x | 691,168 → 54,928 |
| Migrate v1 | F | B=16, F=64 | 0.1013 | 0.0887 | 1.14x | 19,688 → 8,552 |
| Migrate v1 | F | B=16, F=256 | 0.1795 | 0.1487 | 1.21x | 45,800 → 16,328 |
| Migrate v1 | F | B=16, F=1,024 | 0.5023 | 0.4608 | 1.09x | 150,248 → 47,144 |
| Waiver lifecycle | W | U=128, W=32 | 0.3493 | 0.3167 | 1.10x | 27,032 → 26,912 |
| Waiver lifecycle | W | U=128, W=128 | 0.5088 | 0.4324 | 1.18x | 90,104 → 92,688 |
| Waiver lifecycle | W | U=128, W=512 | 1.2185 | 0.9439 | 1.29x | 347,704 → 369,856 |
| Waiver lifecycle | U | W=16, U=64 | 0.2763 | 0.3202 | 0.86x | 16,768 → 16,632 |
| Waiver lifecycle | U | W=16, U=256 | 0.2993 | 0.3362 | 0.89x | 16,768 → 16,632 |
| Waiver lifecycle | U | W=16, U=1,024 | 0.3703 | 0.4640 | 0.80x | 16,768 → 16,632 |
| Applicability projection | C | F=128, C=32 | 1.7954 | 1.8354 | 0.98x | 529,072 → 518,048 |
| Applicability projection | C | F=128, C=128 | 2.0921 | 2.0018 | 1.05x | 549,472 → 546,560 |
| Applicability projection | C | F=128, C=512 | 3.7984 | 2.5445 | 1.49x | 630,928 → 665,920 |
| Applicability projection | F | C=16, F=64 | 0.8678 | 0.8426 | 1.03x | 267,176 → 261,720 |
| Applicability projection | F | C=16, F=256 | 2.8875 | 3.1928 | 0.90x | 1,043,280 → 1,017,856 |
| Applicability projection | F | C=16, F=1,024 | 10.5215 | 11.6707 | 0.90x | 4,154,000 → 4,048,704 |

All 24 before/after canonical SHA-256 values match. The normal scale regression test pins the
expected digests and asserts the exact work counts. The explicit harness emits every row's digest,
five samples, median, allocations, environment, source revision, and unmeasured memory/phase fields.

The largest `B`, `W`, and `C` points pass the 1.2x target at 5.10x, 8.66x, 1.29x, and 1.49x for
compare, migration, waiver count, and owner count respectively. No measured shape is more than 1.25x
slower; the slowest relative points are sparse waiver `W=16, U=1,024` and applicability `C=16, F=256/1,024`. Their absolute medians remain below 12 ms, their report digests match, and allocation
does not increase. The maximum measured allocation ratio is 1.06x. These small direct timing
differences are host-sensitive and should be treated as local evidence, not product-wide claims.

## Reproduction

Run the pre-change harness from the implementation base with the measurement-only work counters and
the same explicit test. For the indexed commit:

```powershell
$env:ARCHLINTER_BASELINE_LOOKUP_SOURCE_REVISION = '7e1127c665fda383cddd2c090c4f5e63a6d5e6ed'
dotnet test tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj --no-restore -c Release `
  --filter 'FullyQualifiedName~RunBaselineLookupEffectMatrix' `
  --logger 'console;verbosity=detailed' -- NUnit.ExplicitTests=true
```

The matrix is explicit and stays out of normal test and acceptance runs. Its work counters are
internal and optional; no public API snapshot or product telemetry was added.
