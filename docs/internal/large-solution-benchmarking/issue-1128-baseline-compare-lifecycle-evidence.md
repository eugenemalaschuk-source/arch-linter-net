# Issue #1128: Indexed baseline comparison and lifecycle evidence

## Scope

Issue #1128 replaces repeated candidate, waiver-occurrence, and owner-descriptor scans with
operation-local indexes. The change preserves legacy tuple matching, structured identity v2/v3,
migration multiplicity and ordering, case sensitivity, waiver alias behavior, and first-owner
attribution. It adds no global cache, public API, or baseline-format change. This is maintenance
stabilization intended for a future v0.10.2 patch candidate; it does not mean that release is complete.

## Lookup complexity and success criteria

Let `B` be baseline entries, `F` candidate findings, `W` waiver occurrences, `U` unmatched rows, and
`C` owner contract descriptors. These are expected indexing and lookup costs under ordinary hash
distribution; they exclude mandatory result construction and sorting. Returning every candidate for
an ambiguous key also adds work proportional to the matches returned.

| Operation | Before | Indexed |
| --- | --- | --- |
| Comparison | `O(B × F)` | `O(B + F)` |
| Migration | `O(B × F)` | `O(B + F)` |
| Waiver lifecycle | `O(W × U)` | `O(W + U)` |
| Applicability projection | `O(F × C)` | `O(F + C)` |

The original success criteria require exact before/after semantic digests and migration multiplicities,
at least `1.2×` speedup at the largest target dimensions (`B=512`, `W=512`, and `C=512`), no tested
shape more than `2×` slower, and no tested shape allocating more than `3×` its before value. The
largest-dimension results are `4.59×` for comparison, `5.15×` for lookup-only migration, `1.22×` for
waiver lifecycle, and `1.65×` for applicability. Across the measured matrices, the maximum slowdown
is `1.88×` and the maximum allocation increase is `1.43×`.

## Measurement method and provenance

The before source is <code>3360a3ef1d6c327f7110c467cd41357b1f0ed94c</code>. The after source containing
the review fixes is <code>8b69845e</code>. The exact measurement-only harness patch is checked in at
[evidence/issue-1128/before-measurement.patch](evidence/issue-1128/before-measurement.patch),
SHA-256 <code>8738717dd6e48b70ca110c1f17994155d035c212396db4dfd1a080c55aaf09be</code>. It adds only the
explicit test harness files; it does not alter production algorithms. Applying it to the before
revision was verified with <code>git apply --check</code>, then the two explicit matrices passed.

Both runs used .NET 10.0.15 on Windows 10.0.19045 x64 with 6 reported processors. Each operation
had one warm-up call followed by five Release samples. The harness forces collection before each
sample, times the operation, records current-thread allocations, and hashes the result outside the
timed interval. The 24-configuration migration rows use FakeBaselineGenerator to isolate lookup
cost from YAML serialization. Realistic migration rows and the differential behavior test use the
real ArchitectureBaselineGenerator. MigrationDigest includes success, resulting YAML, matched,
stale and ambiguous counts, report, configuration violations, and error. Every before/after digest
matches. The detailed test runner echoed each JSON result twice, so artifacts keep one row per
configuration while preserving all five original samples.

Artifacts include all 24 original configurations and the 10 additional realistic configurations:

- [before.json](evidence/issue-1128/before.json) and [after.json](evidence/issue-1128/after.json)
- [realistic-before.json](evidence/issue-1128/realistic-before.json) and
  [realistic-after.json](evidence/issue-1128/realistic-after.json)

The original matrix varies baseline entries B, findings F, waiver occurrences W, unmatched rows U,
and owner descriptors C independently. It covers compare and migration at B=32/128/512, F=128 and
F=64/256/1024, B=16; waiver lifecycle at W=32/128/512, U=128 and U=64/256/1024, W=16; and
applicability projection at C=32/128/512, F=128 and F=64/256/1024, C=16.

## Original 24-configuration matrix

Speedup is before median divided by indexed median; below 1.00x means the indexed operation was
slower. Allocation columns show median bytes before and after.

| Operation and shape | Before ms | Indexed ms | Speedup | Allocated bytes before → indexed |
| --- | ---: | ---: | ---: | ---: |
| Compare v3 (B, B=32, F=128) | 1.1710 | 0.3633 | 3.22x | 915,424 → 437,712 |
| Migrate v1 (B, B=32, F=128) | 0.1777 | 0.0913 | 1.95x | 49,224 → 12,592 |
| Compare v3 (B, B=128, F=128) | 3.0124 | 0.5245 | 5.74x | 2,645,776 → 686,592 |
| Migrate v1 (B, B=128, F=128) | 0.5837 | 0.1146 | 5.09x | 177,528 → 21,088 |
| Compare v3 (B, B=512, F=128) | 7.0041 | 1.5270 | 4.59x | 9,567,040 → 1,681,968 |
| Migrate v1 (B, B=512, F=128) | 1.9010 | 0.3688 | 5.15x | 690,600 → 54,928 |
| Compare v3 (F, B=16, F=64) | 0.4014 | 0.3606 | 1.11x | 363,976 → 247,688 |
| Migrate v1 (F, B=16, F=64) | 0.0945 | 0.0949 | 1.00x | 19,120 → 8,552 |
| Compare v3 (F, B=16, F=256) | 1.2542 | 0.8792 | 1.43x | 1,152,712 → 693,224 |
| Migrate v1 (F, B=16, F=256) | 0.1478 | 0.1757 | 0.84x | 45,232 → 16,328 |
| Compare v3 (F, B=16, F=1024) | 3.0372 | 2.6559 | 1.14x | 4,305,352 → 2,475,080 |
| Migrate v1 (F, B=16, F=1024) | 0.4442 | 0.5092 | 0.87x | 149,680 → 47,144 |
| Waiver lifecycle (W, W=32, U=128) | 0.3408 | 0.3627 | 0.94x | 26,768 → 26,912 |
| Waiver lifecycle (W, W=128, U=128) | 0.4794 | 0.4843 | 0.99x | 89,072 → 92,688 |
| Waiver lifecycle (W, W=512, U=128) | 1.1745 | 0.9590 | 1.22x | 343,600 → 369,856 |
| Waiver lifecycle (U, W=16, U=64) | 0.4485 | 0.2927 | 1.53x | 16,632 → 16,632 |
| Waiver lifecycle (U, W=16, U=256) | 0.3460 | 0.3561 | 0.97x | 16,632 → 16,632 |
| Waiver lifecycle (U, W=16, U=1024) | 0.3921 | 0.5284 | 0.74x | 16,632 → 16,632 |
| Applicability (C, C=32, F=128) | 1.8905 | 1.9578 | 0.97x | 528,040 → 518,048 |
| Applicability (C, C=128, F=128) | 2.2925 | 1.9837 | 1.16x | 548,440 → 546,560 |
| Applicability (C, C=512, F=128) | 4.2956 | 2.6002 | 1.65x | 629,896 → 665,920 |
| Applicability (F, C=16, F=64) | 0.7784 | 0.8731 | 0.89x | 266,656 → 261,720 |
| Applicability (F, C=16, F=256) | 2.9280 | 3.0323 | 0.97x | 1,041,224 → 1,017,856 |
| Applicability (F, C=16, F=1024) | 8.0871 | 15.2155 | 0.53x | 4,145,800 → 4,048,704 |

At the largest declared dimensions, comparison at B=512 is 4.59x faster, index-only migration at
B=512 is 5.15x faster, waiver lifecycle at W=512 is 1.22x faster, and applicability at C=512 is
1.65x faster. The slowest original-matrix point is applicability at C=16, F=1,024 (1.88x slower);
the largest allocation increase is 1.08x for waiver lifecycle at W=512. All 24 report/outcome
digests match. The matrix remains an operation-level estimate of lookup cost, not whole-product
acceleration.

## Realistic key distributions

The additional matrix covers unique identities, mixed 0/1/N match cardinalities, empty and small
baselines with 1,024 findings, scoped strict/audit comparison across multiple contract groups, and
512 genuinely matching waiver occurrences. Migration rows use the real generator and full outcome
digest. The same outcomes are asserted in
[ArchitectureBaselineLookupPerformanceEvidenceTests.Realistic.cs](../../../tests/ArchLinterNet.Core.Tests/ArchitectureBaselineLookupPerformanceEvidenceTests.Realistic.cs).

| Operation | Shape | Before ms | Indexed ms | Speedup | Allocated bytes before → indexed |
| --- | --- | ---: | ---: | ---: | ---: |
| Compare | Unique identities, B=512, F=1,024 | 24.9672 | 2.4705 | 10.11x | 58,446,608 → 4,284,136 |
| Migrate | Unique identities, B=512, F=1,024 | 116.7885 | 116.8364 | 1.00x | 8,066,688 → 8,242,608 |
| Compare | Mixed 0/1/N, B=480, F=800 | 17.0219 | 1.1123 | 15.30x | 43,140,184 → 3,362,008 |
| Migrate | Mixed 0/1/N, B=480, F=800 | 44.5712 | 35.4062 | 1.26x | 3,165,216 → 3,139,584 |
| Compare | Empty baseline, F=1,024 | 0.7592 | 1.0637 | 0.71x | 2,597,992 → 3,076,160 |
| Migrate | Empty baseline, F=1,024 | 7.4540 | 7.8541 | 0.95x | 678,808 → 973,544 |
| Compare | Small baseline B=8, F=1,024 | 1.3827 | 1.2765 | 1.08x | 4,322,472 → 3,097,024 |
| Migrate | Small baseline B=8, F=1,024 | 7.5776 | 8.4196 | 0.90x | 681,160 → 974,264 |
| Compare | Scoped strict/audit groups, B=768, F=768 | 6.4905 | 0.8006 | 8.11x | 4,904,416 → 1,727,576 |
| Waiver lifecycle | 512 matching occurrences | 1.2420 | 0.9180 | 1.35x | 343,600 → 445,008 |

Full realistic migration rows include YAML generation and do not isolate lookup time. Unique-key
migration measured 1.00x, mixed cardinality 1.26x, empty baseline 0.95x, and small baseline 0.90x.
The largest time regression across the realistic matrix is empty-baseline comparison at 1.40x
slower; the largest allocation increase is 1.43x for empty-baseline migration. Both remain within
the 2x time / 3x allocation guard. These measurements make the small-input cost visible and do not
support an end-to-end analysis speedup claim because the optimized phase share is unknown.

## Migration outcome equivalence

The realistic mixed migration test compares the indexed service with a reference that uses the
legacy candidate scans. It uses ArchitectureBaselineGenerator and includes 160 matched entries,
160 stale entries, and 160 ambiguous entries. The canonical digest includes success, resulting YAML,
all three counts, report content, configuration violations, and error text. Both paths produce the
same digest; the test also asserts the individual counts and the presence of generated YAML. This
covers the migration outcome without duplicating unrelated existing migration tests.

## Reproduction

Run in PowerShell from a clone with the baseline and after revisions available. The baseline patch
is the exact file linked above; its SHA-256 is recorded in the artifacts.

```powershell
$repo = (git rev-parse --show-toplevel).Trim()
$before = Join-Path $env:TEMP 'issue-1128-before'
git worktree add --detach $before 3360a3ef1d6c327f7110c467cd41357b1f0ed94c
git -C $before apply --check (Join-Path $repo 'docs/internal/large-solution-benchmarking/evidence/issue-1128/before-measurement.patch')
git -C $before apply (Join-Path $repo 'docs/internal/large-solution-benchmarking/evidence/issue-1128/before-measurement.patch')
dotnet restore (Join-Path $before 'tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj')
Push-Location $before
dotnet build tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj --no-restore -c Release
$env:ARCHLINTER_BASELINE_LOOKUP_SOURCE_REVISION = '3360a3ef1d6c327f7110c467cd41357b1f0ed94c+measurement-patch-8738717dd6e48b70ca110c1f17994155d035c212396db4dfd1a080c55aaf09be'
dotnet test tests/ArchLinterNet.Core.Tests/ArchLinterNet.Core.Tests.csproj --no-build --no-restore -c Release --filter 'FullyQualifiedName~RunBaselineLookupEffectMatrix|FullyQualifiedName~RunBaselineLookupRealisticEffectMatrix' --logger 'console;verbosity=detailed' -- NUnit.ExplicitTests=true
Pop-Location
```

For the indexed run, build the Core test project in the after revision, then use the same no-build test command with
ARCHLINTER_BASELINE_LOOKUP_SOURCE_REVISION='8b69845e'. The matrices are explicit and remain out
of normal test and acceptance runs. Phase share, retained memory, and peak process memory were not
measured.

## Review remediation and validation

The review's dead prior-scan counters and their zero assertions were removed rather than read
artificially; the live indexed work counters remain asserted. The listed body-arrangement, unused
accessor, redundant-using, and simple-type findings were addressed without suppression. Local
validation passed: focused Release Core tests (22 passed), both explicit evidence matrices (2 passed),
make lint-code-size, make lint-architecture, and make public-api-check. The final Qodana result must
be read from CI on the updated PR HEAD.
