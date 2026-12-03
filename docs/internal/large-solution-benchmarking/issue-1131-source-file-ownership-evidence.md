# Issue #1131 source-file ownership evidence

## Semantic contract

The indexed resolver preserves the previous resolution policy. It checks exact file ownership
first; exactly one exact entry resolves, while duplicate exact entries remain unknown even if they
name the same assembly. After an exact miss, all segment-boundary ancestors with the greatest
normalized path-string length participate. Distinct owners at that length remain ambiguous. This
preserves the `.` / `a` tie for `a/Example.cs`; path depth alone does not break that tie. Comparisons
remain ordinal.

Ownership paths are normalized once by `BuildSourcePathAssemblyOwnership`; the index stores the
result verbatim. This matters because the normalization is not idempotent for every accepted path:
`src/App /` becomes `src/App ` on the first pass, and a second pass would remove its trailing
space. A traversal regression test covers this case. Generated-file exclusion still runs before
ownership lookup, and per-root directory-result caches remain bounded by the number of indexed
ownership paths.

## Baseline capture

The baseline is the resolver at `ed3e70a887b6cd692b299d5f2e33d8046a9e9f75`. That commit does not
contain the benchmark test, so the reproducible instrumentation is retained as a patch:

- [Baseline instrumentation patch](issue-1131-baseline-instrumentation.patch), SHA-256
  `ddbaea97742287b59df6aac4722ca8a335b0cc0a6d19932fca0a0ae3e4354f8b`.
- [Baseline raw JSONL](issue-1131-baseline-results.jsonl), SHA-256
  `90d521edd7ba6224c3656d80f9a461582fc2d475efc64b6ed4a0e5246665f8a8`.

The patch applies cleanly to the baseline commit and was run from a fresh detached worktree. The
raw file contains five repetitions for each independent `(P,F)` shape. Environment: .NET runtime
`10.0.14`, macOS `15.8.3`, x64, six reported processors. This re-run recorded `1,112` resolver
allocated bytes per file; the earlier PR summary reported `1,128`. The raw result file and patch
are the reproducible baseline for this revision.

The legacy resolver checks every ownership entry for exact matches, then checks every entry again
for ancestor matches and sorts the candidates. With no exact matches, this produces `2 × P × F`
entry examinations and one sorted ancestor candidate per file in this fixture. Resolver time is
measured inside that method. Source-scan time also includes in-memory file enumeration, reads, line
counting, and Roslyn parsing. The traversal-construction timing and retained-byte delta include
more than ownership-entry preparation, so they are not reported as an isolated preparation cost.

| P ownership entries | F source files | Entry examinations per scan | Resolver median ms (range) | Source scan median ms (range) | Resolver share of scan | Resolver bytes / file | Traversal retained bytes, approx. |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 2 | 8 | 32 | 0.0638 (0.0591–0.2092) | 0.4218 (0.4056–1.4906) | 14.95% | 1,112 | 1,432 |
| 2 | 32 | 128 | 0.1910 (0.1884–0.2068) | 1.2830 (1.2720–1.4003) | 14.89% | 1,112 | 1,456 |
| 2 | 96 | 384 | 0.5371 (0.5327–0.5563) | 3.5241 (3.5225–3.8553) | 15.22% | 1,112 | 1,432 |
| 8 | 8 | 128 | 0.0783 (0.0658–0.0816) | 0.5584 (0.4389–0.6047) | 14.57% | 1,112 | 1,648 |
| 8 | 32 | 512 | 0.2184 (0.2176–0.2203) | 1.4064 (1.3934–1.4193) | 15.52% | 1,112 | 1,672 |
| 8 | 96 | 1,536 | 0.6338 (0.5566–0.6524) | 4.0815 (3.9977–4.0904) | 15.55% | 1,112 | 1,648 |
| 24 | 8 | 384 | 0.0674 (0.0645–0.0700) | 0.4138 (0.4027–0.4175) | 16.29% | 1,112 | 2,848 |
| 24 | 32 | 1,536 | 0.2331 (0.2276–0.2398) | 1.2868 (1.2802–1.3166) | 18.19% | 1,112 | 2,848 |
| 24 | 96 | 4,608 | 0.6685 (0.6634–0.6788) | 3.6657 (3.6559–3.6893) | 18.22% | 1,112 | 2,872 |

At `P=24`, `F=96`, removing only the measured resolver phase gives a source-scan ceiling of about
`22.3%` (`1 / (1 - 0.1822) - 1`). This is a microbenchmark phase bound, not a CLI speedup estimate.

## Indexed result

The candidate raw records are in [issue-1131-indexed-results.jsonl](issue-1131-indexed-results.jsonl),
SHA-256 `373ac3c3ab9770c362857b41dcf9f91147d390ff7f9b1424dcf3aadf1a4febd9`. They were captured
from commit `6e11665bb4924684c8eaf05014c84ba0c80fab6a` in the same .NET/macOS environment, with five
repetitions per shape. Each raw record includes the canonical source-fact hash and measured work.

| P ownership entries | F source files | Index entries / exact probes / ancestor probes | Owner phase share of scan | Index prep + resolution ms (range) | Source scan median ms (range) | Resolver bytes / file | Retained index bytes, approx. |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 2 | 8 | 2 / 8 / 16 | 4.97% | 0.0162 (0.0161–0.2695) | 0.3322 (0.3258–1.4435) | 177.00 | 680 |
| 2 | 32 | 2 / 32 / 64 | 3.58% | 0.0354 (0.0337–0.0390) | 0.9641 (0.9419–1.1145) | 164.25 | 680 |
| 2 | 96 | 2 / 96 / 192 | 3.44% | 0.0894 (0.0730–0.1048) | 2.5907 (2.4297–8.0649) | 161.42 | 680 |
| 8 | 8 | 8 / 8 / 16 | 6.64% | 0.0207 (0.0190–0.0223) | 0.3116 (0.3082–0.3153) | 274.00 | 2,232 |
| 8 | 32 | 8 / 32 / 64 | 3.70% | 0.0323 (0.0312–0.0378) | 0.8820 (0.8741–0.9089) | 188.50 | 2,232 |
| 8 | 96 | 8 / 96 / 192 | 2.97% | 0.0752 (0.0720–0.0762) | 2.5285 (2.4770–2.5458) | 169.50 | 2,232 |
| 24 | 8 | 24 / 8 / 16 | 5.99% | 0.0187 (0.0179–0.0191) | 0.3118 (0.3104–0.3140) | 274.00 | 4,904 |
| 24 | 32 | 24 / 32 / 64 | 4.17% | 0.0386 (0.0366–0.0651) | 0.9187 (0.8950–1.0906) | 222.50 | 4,904 |
| 24 | 96 | 24 / 96 / 192 | 3.94% | 0.1049 (0.0840–0.1202) | 2.6308 (2.5139–3.0539) | 180.83 | 4,904 |

The fixture places files in distinct feature directories beneath `src/Project000`; it records `F`
cache misses, no hits, and stores no more than `P` query paths. Each uncached lookup probes the
feature directory and its owning project directory. Ordinary parameterized tests cover all nine
`P×F` shapes and assert the ownership hashes, exact probes, ancestor probes, index entries, and
cache counts. Only the explicit test measures time, allocation, and retained memory.

For `P=24`, `F=96`, indexed preparation plus resolution has a `0.1049 ms` median, about `84.2%`
below the best baseline resolver sample (`0.6634 ms`). Resolver allocation is `180.83` bytes per
file versus the rerun baseline's `1,112` bytes, an `83.7%` reduction. The measured source-scan
median was `2.6308 ms` in the candidate batch versus `3.6657 ms` in the baseline batch; these
separate five-sample synthetic runs are descriptive and do not establish whole-CLI acceleration.

Both implementations produced the same actual canonical hashes:

| F source files | Baseline and indexed SHA-256 |
|---:|---|
| 8 | `377b365ecbab29b2e10baf641510b722988858c8562abddf842f517486d37d60` |
| 32 | `9282b92ede896351965e15d83fb118852ccf1a5bb6cdaf0e13932fda4403bee7` |
| 96 | `1b781969a0610b1fc6c3daddc7c75fc96941c19374bb1c75f84d42177d5816e2` |

Approximate retained index memory stays constant across `F` at each `P` and grows with ownership
entries: `680`, `2,232`, and `4,904` bytes for `P=2`, `8`, and `24`. These are managed-heap deltas,
not process peak memory or exact object sizes.

## Reproduction

The baseline commit does not contain `SourceFileOwnershipWorkBenchmarkTests.cs`; first apply the
checked-in instrumentation patch. Run the commands from this repository root:

```sh
BASELINE_SHA=ed3e70a887b6cd692b299d5f2e33d8046a9e9f75
BASELINE_WORKTREE=/tmp/arch-linter-issue1131-baseline
BASELINE_PATCH="$PWD/docs/internal/large-solution-benchmarking/issue-1131-baseline-instrumentation.patch"

git worktree add --detach "$BASELINE_WORKTREE" "$BASELINE_SHA"
git -C "$BASELINE_WORKTREE" apply --check "$BASELINE_PATCH"
git -C "$BASELINE_WORKTREE" apply "$BASELINE_PATCH"
(cd "$BASELINE_WORKTREE" && dotnet restore ArchLinterNet.slnx)
(cd "$BASELINE_WORKTREE" && ARCH_LINTERNET_BENCHMARK_REVISION="$BASELINE_SHA" dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureBaselineSourceOwnershipEvidence" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=All)
```

Run the deterministic candidate matrix as ordinary tests, then capture candidate resource data from
the indexed implementation:

```sh
dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~SourceFileOwnershipWorkBenchmarkTests"
ARCH_LINTERNET_BENCHMARK_REVISION=6e11665bb4924684c8eaf05014c84ba0c80fab6a dotnet test tests/ArchLinterNet.Core.Tests --no-restore -c Release --filter "FullyQualifiedName~CaptureIndexedSourceOwnershipEvidence" --logger "console;verbosity=normal" -- NUnit.ExplicitTests=All
```

The explicit test is hardware-sensitive. With NUnit adapter `6.3.1`, use
`NUnit.ExplicitTests=All` to include `[Explicit]` tests; `true` left the explicit benchmark out of
the test run in the captured environment. The index preparation step still compares discovered
project roots with all configured source roots (`O(P×R)` in the worst case). This ownership
microbenchmark supplies explicit ownership and does not measure that setup path.
