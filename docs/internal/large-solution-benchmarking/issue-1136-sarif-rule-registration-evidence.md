# SARIF rule registration evidence (#1136)

## Baseline provenance and workload

This is the pre-change baseline for the post-v0.10.0 stabilization work in #1136. The CLI and
Core source matched revision `e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d` before and after the
capture. The working tree added the focused fixture and the in-progress OpenSpec proposal.

The local runner was a Mac mini (`Macmini8,1`, Intel Core i5-8500B, six logical processors,
32 GiB RAM) running macOS 15.8.3 (24H241) and an x64 .NET 10.0.14 process. The fixture ran in
Release using SDK 10.0.402, Microsoft.NET.Test.Sdk 18.12.0, NUnit 4.6.1 and NUnit adapter 6.3.1.
The CLI runtime returned `0.1.0` for the SARIF driver version. Tiered compilation was disabled
for this capture.

`StructuredSarifCompositionTests` passes one strict-mode outcome to `StructuredReportRenderer`
using the real `CliRuntime`. It generates `f` findings per source and `r` IDs per source, for
four sources and final totals `F = 4f` and `R = 4r`.

- Native dependency violations with IDs `shared-NNNN` and distinct type names.
- Imported findings with the same raw policy IDs, distinct paths, and fixed evidence provenance.
  Their final IDs are `external-evidence:shared-NNNN`.
- Canonical annotation diagnostics with codes `code-NNNN` and distinct subjects.
- Applicability findings with policy IDs `applicability-NNNN` and distinct required controls,
  built through the Core evaluator and projector.

Each source uses `finding index % r` as its rule suffix, with reverse-order input enumeration.
The same-rule family keeps one rule per source, so final `R = 4` throughout that family. The
imported and annotation namespaces require distinct final IDs in a mixed-source run. The
all-distinct family has `r = f`. Two intermediate rule counts at `F = 2,048` vary cardinality
while holding finding volume constant. A separate collision case covers ordinal case variants,
the imported namespace, and descriptor precedence across the composition stages.

## Measurements

Each shape has three warmups and seven timed calls. The timer wraps the synchronous
`StructuredReportRenderer.Render` call, including native and imported Core formatting and the
CLI composition and serialization passes. Input projection, runtime creation, JSON inspection,
output hashing, and forced garbage collections are outside the timed interval. Allocation is
the rendering thread's `GC.GetAllocatedBytesForCurrentThread` delta, including returned output.

The fixture also renders once outside the timed samples and takes a before/after
`GC.GetTotalMemory(forceFullCollection: true)` difference while keeping the returned string
alive. This is a single approximate process-wide managed-heap observation per shape. It can be
smaller than the UTF-16 output payload because other managed objects can be collected during
the observation. The `Output byte count` is exactly two bytes per UTF-16 code unit and excludes
string headers. Peak retained memory, process working set, and retained bytes attributable to
rule registration are **not measured**. The returned string is the only object deliberately
kept from the measured render, and no heap profiler was used.

| Shape | F findings | R rules | Legacy ID comparisons | Expected indexed registration lookups | Renderer ms, median (range) | Allocated bytes, median | Output byte count | Managed-heap delta, bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Same-rule small | 128 | 4 | 223 | 65 | 10.486 (9.447–11.243) | 3,817,272 | 545,184 | 410,888 |
| All-distinct small | 128 | 128 | 7,632 | 96 | 12.200 (11.162–14.234) | 4,799,240 | 564,592 | 430,296 |
| Same-rule medium | 512 | 4 | 895 | 257 | 40.765 (39.843–43.538) | 15,130,376 | 2,174,694 | 1,680,336 |
| All-distinct medium | 512 | 512 | 122,688 | 384 | 68.943 (67.054–73.032) | 26,275,960 | 2,254,454 | 1,753,824 |
| Same-rule large | 2,048 | 4 | 3,583 | 1,025 | 163.626 (157.543–172.964) | 60,375,080 | 8,692,710 | 4,757,360 |
| Large, 32 rules per source | 2,048 | 128 | 100,272 | 1,056 | 186.486 (179.467–198.824) | 68,865,400 | 8,713,078 | 4,779,552 |
| Large, 128 rules per source | 2,048 | 512 | 417,984 | 1,152 | 236.923 (232.967–239.557) | 96,116,256 | 8,774,006 | 4,841,984 |
| All-distinct large | 2,048 | 2,048 | 1,965,312 | 1,536 | 472.112 (461.401–484.046) | 219,820,352 | 9,014,646 | 5,082,624 |

The raw capture stores 56 samples with runtime metadata, allocation counts, the UTF-8 SHA-256
of the final sample's raw SARIF for each shape, and a canonical digest that repairs the value
of each existing `ruleIndex` by resolving its `ruleId` against the final table before hashing.
The digest preserves index presence, rule and result order, and all other payload fields. It
allows a comparison across the index correction. SHA-256 of the baseline JSONL is
`da517b83c410f9b206e27df1f87f6f04d16914b27263dcf1108452db795db6e5`.
[Baseline raw samples](evidence/issue-1136/baseline.jsonl)

## Deterministic work and acceptance

The comparison count is derived from the three legacy linear scans. A comparison is one
examination of a descriptor ID. Each of the `r` imported descriptors scans the existing
native and previously added imported rules until a miss, because Core already deduplicates
imported rules. Annotation and applicability each perform one scan per finding. They scan
`2r` and `3r` preceding descriptors, respectively, plus the rules already registered within
that source. For zero-based ordinal `j` in the sequence of new rules, each first registration
examines `seed + j` descriptors and each repeat examines `seed + j + 1`. Every rule within
each source occurs `f/r` times. Summing these terms gives
`(15r² - 3r)/2 + (f - r)(6r + 1)` ID comparisons per run. It gives `7f - 1` for the same-rule
family and the triangular sum of the array sizes from `f` to `4f - 1` for the all-distinct
family. These are source-derived counts. Sorting, cloning, and document serialization have
their own costs.

One shared ordinal registry should replace the scans with `r + 2f` registration lookups
after `r` native seed registrations, with one final CLI rule sort and a single pass over
results to remap their indexes. The temporary registry and remap storage should grow
with `R`. The all-distinct workloads should show lower renderer time and allocation, while
JSON formatting and serialization costs remain visible across the matrix. The counts
compare work units of different cost, so their ratio does not predict elapsed speedup.

The baseline focused run passed the eight scale cases and the mixed-source descriptor,
ordering, namespace, and diagnostic-property check. The index regression failed on the
baseline as expected. The result for `Annotation.A` carries `canonical-annotation:New`, but
its final rule index selects `external-evidence:Check`.
The current Core formatters in this fixture do not emit native or imported indexes; the
annotation results exercise the remapping contract.

The acceptance checks are final index correctness, canonical digest parity, removal of
growing-array rule searches, and a measurable improvement in the large all-distinct
renderer shape. A digest or index mismatch, remaining repeated full-table scans, or
registry storage growing with `F` at fixed `R` rejects the implementation. A repeatable
same-rule slowdown outside baseline variation, or no measurable all-distinct improvement
after a same-runner rerun, warrants stopping and revisiting the optimization.

Rule-registration phase share within the renderer and renderer phase share within the
complete CLI are **not measured**. This capture times direct rendering on prepared outcomes
without timing individual scans, validation, or publication. For a measured phase share
`p` and phase speedup `s`, the total speedup bound would be
`1 / ((1 - p) + p / s)` with limit `1 / (1 - p)`. A numeric bound and a whole-CLI speedup
are unavailable from this fixture.

## Indexed comparison

The candidate was captured from the baseline revision plus the production patch whose
SHA-256 was `144e494bbbaa23d71bfad7875905a39dd0094c8909f0b26941df17bba3728cf8`. The
workloads, runner, runtime, warmup count, and measurement boundaries match the baseline.
The candidate fixture adds a correctness check without changing the timed workload.
Its SHA-256 is `32cb5c5c31e2f5a7e5e8788acc152524d277d39d7636708443e8bcbe9a71131f`.
Candidate JSONL SHA-256 is `a91ebac8a4f66eb1df694c6154ed33e9f6f7a6b572dae719efeafc2dab72238f`.
[Candidate raw samples](evidence/issue-1136/candidate.jsonl)

The implementation seeds `r` native entries, then performs one registration lookup per
imported descriptor, canonical annotation, or applicability finding. The resulting
`r + 2f` registration lookups match the expected counts in the baseline table. The final
composition pass stably sorts rules by ordinal ID and builds an append-to-final index map,
including any duplicate or ID-less descriptors already present. It inspects all `F` results
and checks the original descriptor ID for the `f` indexed results in the benchmark. Each of
those references maps directly to its final position. Registration and incoming imported
indexes resolve to the first descriptor registered for the ID. The largest all-distinct
shape uses 512 seed insertions, 1,536 registration lookups, and 512 direct remaps, replacing
1,965,312 descriptor comparisons in the legacy registration paths. These counts follow from
the executed loops and verified fixture dimensions. The timer includes JSON operations
and the remaining Core formatting sorts. Dictionary internals were not instrumented.

| F findings | R rules | Renderer ms, median (range) | Time change | Allocated bytes, median | Allocation change | Output byte count | Managed-heap delta, bytes |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 128 | 4 | 10.735 (9.602–11.325) | +2.4% | 3,887,600 | +1.8% | 545,184 | −572,768 |
| 128 | 128 | 11.074 (9.464–12.116) | −9.2% | 4,187,168 | −12.8% | 564,592 | −699,000 |
| 512 | 4 | 39.690 (38.590–42.885) | −2.6% | 15,418,728 | +1.9% | 2,174,694 | 1,674,064 |
| 512 | 512 | 46.181 (45.364–47.811) | −33.0% | 16,645,560 | −36.7% | 2,254,454 | 1,249,688 |
| 2,048 | 4 | 171.478 (159.191–195.814) | +4.8% | 61,540,128 | +1.9% | 8,692,710 | 4,760,200 |
| 2,048 | 128 | 172.116 (168.866–181.435) | −7.7% | 61,844,880 | −10.2% | 8,713,078 | 4,780,944 |
| 2,048 | 512 | 173.674 (171.611–183.991) | −26.7% | 62,783,480 | −34.7% | 8,774,006 | 4,842,008 |
| 2,048 | 2,048 | 181.258 (176.623–188.600) | −61.6% | 66,508,160 | −69.7% | 9,013,670 | 5,081,512 |

All eleven focused checks passed, including a regression with pre-existing duplicate and
ID-less descriptors. The regression verifies that a native result keeps its original
descriptor and a later annotation using the same ID selects the first descriptor.
The broader focused suite passed all 46 checks. All eight canonical digests match, and
each candidate raw SARIF digest matches its normalized baseline digest. The output byte
counts differ by 976 bytes in the largest all-distinct shape because the corrected indexes
use fewer digits. The same-rule timing ranges overlap and median allocations are 1.8–1.9%
higher. The largest all-distinct render improved from 472.112 to 181.258 ms and its allocated
bytes fell from 219,820,352 to 66,508,160. The registry and the final rule-ordering
structures retain entries only for the run's descriptors. Their storage grows with `R`
on the measured shapes, and all become collectible once rendering returns. The
negative managed-heap deltas in the two smallest workload shapes reflect unrelated heap
changes during the forced-collection observations. Peak retained memory and registry-only
retained bytes remain **not measured** for the candidate.

## Reproduction

The capture inputs are stored alongside the raw samples so reproduction does not depend on
untracked files from the original runner. `candidate-fixture.txt` is the exact focused fixture
used for both captures (SHA-256 `32cb5c5c31e2f5a7e5e8788acc152524d277d39d7636708443e8bcbe9a71131f`).
`candidate-production.patch.gz` contains the exact production patch used for the candidate; its
decompressed SHA-256 is `144e494bbbaa23d71bfad7875905a39dd0094c8909f0b26941df17bba3728cf8`.

From a checkout containing these evidence files, create a clean worktree at the baseline and
copy the stored fixture into it:

```sh
source_root=$(git rev-parse --show-toplevel)
baseline_worktree=$(mktemp -d /tmp/archlinternet-issue1136-baseline.XXXXXX)
rmdir "$baseline_worktree"
git worktree add --detach "$baseline_worktree" e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d
cp "$source_root/docs/internal/large-solution-benchmarking/evidence/issue-1136/candidate-fixture.txt" \
  "$baseline_worktree/tests/ArchLinterNet.Cli.Tests/StructuredSarifCompositionTests.cs"
cd "$baseline_worktree"
dotnet restore tests/ArchLinterNet.Cli.Tests
dotnet test tests/ArchLinterNet.Cli.Tests --no-restore -c Release \
  --filter 'FullyQualifiedName~StructuredSarifCompositionTests&FullyQualifiedName!~CaptureRendererEvidence&FullyQualifiedName!~SeededDescriptorTests' \
  --logger 'console;verbosity=normal'
ARCH_LINTERNET_BENCHMARK_REVISION=$(git rev-parse HEAD) DOTNET_TieredCompilation=0 \
  dotnet test tests/ArchLinterNet.Cli.Tests --no-restore -c Release \
  --filter 'FullyQualifiedName~StructuredSarifCompositionTests.CaptureRendererEvidence' \
  --logger 'console;verbosity=normal' -- NUnit.ExplicitTests=All \
  > /tmp/archlinternet-issue1136-baseline.log 2>&1
sed -n 's/^SARIF_EVIDENCE //p' /tmp/archlinternet-issue1136-baseline.log
```

The baseline index regression is expected to fail because it demonstrates the defect this
change fixes. Apply the stored production patch in the same worktree to reproduce the candidate;
the benchmark revision remains `baseline+patch.sha256.<digest>` and is derived from the exact
patch bytes:

```sh
candidate_patch_gz="$source_root/docs/internal/large-solution-benchmarking/evidence/issue-1136/candidate-production.patch.gz"
candidate_patch=/tmp/archlinternet-issue1136-candidate.patch
gzip -dc "$candidate_patch_gz" > "$candidate_patch"
git apply "$candidate_patch"
sarif_candidate_sha=$(shasum -a 256 "$candidate_patch" | cut -d' ' -f1)
dotnet test tests/ArchLinterNet.Cli.Tests --no-restore -c Release \
  --filter 'FullyQualifiedName~StructuredSarifCompositionTests&FullyQualifiedName!~CaptureRendererEvidence' \
  --logger 'console;verbosity=normal'
ARCH_LINTERNET_BENCHMARK_REVISION="$(git rev-parse HEAD)+patch.sha256.$sarif_candidate_sha" \
  DOTNET_TieredCompilation=0 dotnet test tests/ArchLinterNet.Cli.Tests --no-restore -c Release \
  --filter 'FullyQualifiedName~StructuredSarifCompositionTests.CaptureRendererEvidence' \
  --logger 'console;verbosity=normal' -- NUnit.ExplicitTests=All \
  > /tmp/archlinternet-issue1136-candidate.log 2>&1
sed -n 's/^SARIF_EVIDENCE //p' /tmp/archlinternet-issue1136-candidate.log
```
