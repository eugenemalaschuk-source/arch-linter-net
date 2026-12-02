# Issue #1131 source-file ownership evidence

## Baseline and decision gate

The before run used the feature branch base `ed3e70a887b6cd692b299d5f2e33d8046a9e9f75`
(`origin/main` on branch creation), .NET `10.0.14`, macOS `15.8.3`, x64, and six reported
processors. It ran the explicit `SourceFileOwnershipWorkBenchmarkTests` fixture five times per
shape. Observer-enabled resolver timing and allocation were measured around the ownership call;
source-scan timing includes in-memory file enumeration, reads, line counting, and Roslyn parsing.
The fixture has no exact file matches, places every file below `src/Project000`, and varies
ownership entries `P` and source files `F` independently. All names and paths are synthetic.

| P projects / ownership entries | F source files | Expected / observed entry examinations | Resolver share of source scan | Resolver median ms (range) | Source scan median ms (range) | Resolver allocated bytes / file | Ownership preparation retained bytes (approx.) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 2 | 8 | 32 / 32 | 14.01% | 0.0582 (0.0518–0.1897) | 0.3788 (0.3694–1.3162) | 1,128 | 1,440 |
| 2 | 32 | 128 / 128 | 13.10% | 0.1485 (0.1459–0.1741) | 1.1329 (1.1146–1.2995) | 1,128 | 1,440 |
| 2 | 96 | 384 / 384 | 13.17% | 0.4102 (0.4040–0.4277) | 3.2465 (3.0556–3.3763) | 1,128 | 1,464 |
| 8 | 8 | 128 / 128 | 14.13% | 0.0538 (0.0512–0.0591) | 0.3747 (0.3651–0.4728) | 1,128 | 1,656 |
| 8 | 32 | 512 / 512 | 13.97% | 0.1583 (0.1548–0.2518) | 1.1283 (1.1077–1.8441) | 1,128 | 1,656 |
| 8 | 96 | 1,536 / 1,536 | 13.81% | 0.4367 (0.4300–0.4470) | 3.1626 (3.1213–3.1892) | 1,128 | 1,656 |
| 24 | 8 | 384 / 384 | 15.21% | 0.0593 (0.0579–0.0595) | 0.3877 (0.3846–0.3897) | 1,128 | 2,856 |
| 24 | 32 | 1,536 / 1,536 | 17.54% | 0.2137 (0.1994–0.2154) | 1.2121 (1.1917–1.2506) | 1,128 | 2,856 |
| 24 | 96 | 4,608 / 4,608 | 17.78% | 0.6371 (0.6068–0.7653) | 3.5852 (3.4402–3.6553) | 1,128 | 2,856 |

The current no-exact-match path examines every ownership entry once for exact matching and once
again for ancestors: `2 × F × P` entry examinations. The fixture has one matching ancestor per
file, so it also sorts one ancestor candidate per file. At `P=24`, `F=96`, resolver work takes a
median `17.78%` of the source scan (range `17.31–20.93%`); removing that phase entirely would cap
the source-scan speedup at approximately `1 / (1 - 0.1778) = 1.216`, or `21.6%`. Including the
separate ownership-entry preparation time (`0.0451 ms` median at this size) gives an approximate
source ownership preparation-plus-resolution share of `18.8%` and a `23.1%` source-traversal
ceiling. The full Core/CLI ceiling is lower because this fixture measures only the source-fact
traversal.

Current per-file resolver allocation is `1,128` bytes. Construction allocated `2,112` bytes at
`P=24`. The approximate `2,856` retained-byte delta measures the traversal and its current owner
entry list after a full collection; it is not an isolated object-size measurement. The baseline
does not retain an ownership index. These managed-heap values are environment-labelled estimates,
not process peak memory.

### Expected effect and success / kill criteria

For `P=24`, `F=96`, and no exact matches, the index is expected to replace `4,608` per-file entry
examinations plus candidate sorting with `24` ownership-entry registrations, `96` exact-path
probes, and at most `192` ancestor-path probes for this fixture's two relevant ancestor segments
per unique directory. Repeated files in one directory should use the directory cache after their
exact-path probes. The local timing target includes index preparation and all per-file lookups.

Success requires all of the following:

- The nine-shape canonical ownership digests remain identical to their baseline values.
- At `P=24`, `F=96`, entry examinations fall from `4,608` to zero; index registrations equal `P`, exact probes equal `F`, and ancestor probes remain bounded by path depth and uncached directories.
- The median indexed preparation-plus-resolution time at the largest shape is below the best baseline resolver sample, `0.6068 ms`, while its per-file resolver allocation is below `1,128` bytes.
- Retained index memory is reported at all three `P` values, grows linearly with ownership entries, and does not retain per-file directory-cache entries after a scan.

Reconsider or kill the index if semantic digests change, per-file work still scales with `P`, the
largest-shape preparation-plus-resolution median does not beat `0.6068 ms`, or retained state grows
with `F` after scanning. Small-shape wall time remains descriptive because the baseline includes
sub-millisecond runs with wide outliers; use deterministic work and per-file allocation there.

## Reproduction

The baseline command was:

```sh
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~SourceFileOwnershipWorkBenchmarkTests" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
```

The explicit fixture writes one JSON row per `(P,F)` shape. The rows above summarize the five-run
medians and observed ranges. Post-change measurements and variance analysis will be added below
after the same command runs against the indexed implementation.

## Post-change result

The final indexed run used the same .NET `10.0.14`, macOS `15.8.3`, x64, six-processor environment
and five repetitions per `(P,F)` shape. The test asserts the generated canonical source-fact digest,
index and probe counts, and that lookup allocation stays below the baseline's `1,128` bytes/file.
In the baseline resolver, `src/Project000` is the nearest unique owner of every fixture file, so
these expected hashes also represent the baseline output. The hashes are identical across
ownership-entry counts for each `F`:

| F source files | Canonical SHA-256 |
|---:|---|
| 8 | `377b365ecbab29b2e10baf641510b722988858c8562abddf842f517486d37d60` |
| 32 | `9282b92ede896351965e15d83fb118852ccf1a5bb6cdaf0e13932fda4403bee7` |
| 96 | `1b781969a0610b1fc6c3daddc7c75fc96941c19374bb1c75f84d42177d5816e2` |

| P entries / F files | Index entries / exact probes / ancestor probes | Owner phase share of scan | Index prep + resolution ms (range) | Source scan ms (range) | Resolver allocated bytes / file | Retained index bytes (approx.) |
|---:|---:|---:|---:|---:|---:|---:|
| 2 / 8 | 2 / 8 / 16 | 5.01% | 0.0173 (0.0162–0.3037) | 0.3447 (0.3403–1.4246) | 145 | 680 |
| 2 / 32 | 2 / 32 / 64 | 3.70% | 0.0375 (0.0362–0.0392) | 1.0091 (0.9853–1.0689) | 132.25 | 680 |
| 2 / 96 | 2 / 96 / 192 | 3.46% | 0.0947 (0.0908–0.0989) | 2.7238 (2.6949–2.9339) | 129.42 | 680 |
| 8 / 8 | 8 / 8 / 16 | 5.70% | 0.0258 (0.0212–0.0349) | 0.4715 (0.3617–0.4886) | 242 | 2,232 |
| 8 / 32 | 8 / 32 / 64 | 3.80% | 0.0414 (0.0399–0.0468) | 1.0887 (1.0808–1.1173) | 156.5 | 2,232 |
| 8 / 96 | 8 / 96 / 192 | 3.15% | 0.0966 (0.0943–0.1020) | 3.0968 (3.0527–3.1346) | 137.5 | 2,232 |
| 24 / 8 | 24 / 8 / 16 | 6.18% | 0.0228 (0.0208–0.0240) | 0.3673 (0.3304–0.3891) | 242 | 4,904 |
| 24 / 32 | 24 / 32 / 64 | 4.17% | 0.0401 (0.0377–0.0415) | 0.9549 (0.9359–1.0325) | 190.5 | 4,904 |
| 24 / 96 | 24 / 96 / 192 | 3.42% | 0.0983 (0.0837–0.1033) | 2.6965 (2.6116–2.8687) | 148.83 | 4,904 |

Every shape recorded zero owner-entry examinations and zero sorted ancestor candidates. The fixture
uses a distinct source directory per file, so it records `F` directory-cache misses, no hits, and
stores at most `P` query paths. That cache is local to each root scan, bounded by the number of
unique owner paths, and is not retained by the index. Index preparation allocated 248 bytes at
`P=2`, 1,216 bytes at `P=8`, and 2,816 bytes at `P=24`; approximate retained index memory was
constant across `F` at each `P` and grew with `P`.

At `P=24`, `F=96`, indexed preparation plus resolution took `0.0983 ms` median, below the best
baseline resolver-only sample (`0.6068 ms`) by about `84%`. Resolver allocation fell from `1,128`
to about `149` bytes/file. The measured owner phase was `3.42%` of the source scan, compared with
the baseline resolver's `17.78%`. The whole source-scan median in this candidate batch was
`2.6965 ms` versus the baseline's `3.5852 ms`; this is one five-sample batch, so it remains
descriptive rather than a universal speed claim.

The issue's decision gate passed: canonical facts match baseline expectations, per-file owner-entry
examinations are zero, the largest-shape indexed phase beats the baseline best, per-file allocation
is below baseline, and retained index memory depends on ownership entries rather than file count.
The whole-scan timing caveat above remains part of the evidence.

Candidate reproduction command:

```sh
ARCH_LINTERNET_BENCHMARK_REVISION=working-tree-candidate-bucket-summary dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~SourceFileOwnershipWorkBenchmarkTests" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=true
```
