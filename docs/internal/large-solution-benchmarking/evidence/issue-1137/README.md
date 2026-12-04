# CEL environment identity reuse evidence (#1137)

This report reuses the existing CEL BenchmarkDotNet suite and the #502/#1123 evidence approach.
It is a focused CEL context/selector measurement, not an overall CLI speed claim.

OpenSpec: not applicable. This is an internal, behavior-preserving optimization; the existing
`cel-profile-v1` spec already requires immutable environments, full object-catalog identity, and
cross-catalog isolation. No user-visible CEL contract or public API changes.

## Workload and baseline

- Production baseline: `e52f60d417c3e33a5e3c5b72d86dd64a7412eb5d` (`origin/main` when the issue branch was created).
- BenchmarkDotNet: 0.15.8; Release `ShortRun` (1 launch, 3 warmups, 3 measured iterations).
- Runner: Windows 11 10.0.26300.10075, AMD Ryzen 7 255, x64, .NET SDK 10.0.402 / runtime 10.0.15.
- Catalog scale `S`: 1, 4, or 16 immutable object schemas, each with the same five-member shape. The context uses the first entry; the others scale catalog identity serialization independently.
- `BuildContext_StableHandles` times a complete warm context: builder creation, two typed `Set()` calls, and `Build()`.
- `BuildColdPredicateContextAndEvaluate` times a fresh environment, public `CompilePredicate`, full context population, and one predicate evaluation.
- The compile-key measurement uses the real warm `CompilePredicate` path. `ConstructKeyIsolated` is retained as a raw identity/key control and is expected to remain unchanged by the optimization.

### Reproduction commands

Warm and cold-construction matrix:

```powershell
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildFullEnvironment*' '*ContextConstructionBenchmarks.BuildContext_StableHandles*' '*ContextConstructionBenchmarks.ConstructBuilderOnly_WithObjectCatalog*' '*CacheIdentityBenchmarks.ConstructKeyIsolated*' '*CacheIdentityBenchmarks.CreateKey_ViaCompilePredicate*' --job short --allStats --artifacts 'BenchmarkDotNet.Artifacts/issue-1137-current-base-S1-S4-S16'
```

Cold first-use matrix:

```powershell
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildColdPredicateContextAndEvaluate*' --job short --allStats --artifacts 'BenchmarkDotNet.Artifacts/issue-1137-current-base-cold-first-use'
```

The 99.9% error values below are BenchmarkDotNet confidence-interval half-widths. ShortRun timing
intervals are wide, so these values establish a current environment-labelled sample, not a stable
hardware-independent speedup claim. `MemoryDiagnoser` allocations are per operation. Retained/peak
heap memory is not measured by this suite.

## Before-change measurements

All values are `mean ± error; allocated bytes/op`.

| Measurement | S=1 | S=4 | S=16 |
|---|---:|---:|---:|
| Cold `BuildFullEnvironment` | 1.546 ± 0.350 µs; 4.33 KB | 4.652 ± 0.450 µs; 11.76 KB | 16.480 ± 4.441 µs; 40.86 KB |
| Warm full `BuildContext_StableHandles` | 737.8 ± 491.0 ns; 3.02 KB | 1.4458 ± 0.3005 µs; 4.52 KB | 2.9252 ± 0.5706 µs; 11.57 KB |
| Warm `ConstructBuilderOnly_WithObjectCatalog` | 251.8 ± 154.0 ns; 1.66 KB | 562.7 ± 76.1 ns; 3.15 KB | 1.9660 ± 0.7308 µs; 10.20 KB |
| Raw `ConstructKeyIsolated` | 272.6 ± 493.4 ns; 1.79 KB | 440.6 ± 1,239.1 ns; 3.28 KB | 1.4784 ± 3.8792 µs; 10.34 KB |
| Warm public `CompilePredicate` returning its key | 1.7518 ± 2.5977 µs; 6.28 KB | 2.1350 ± 2.4655 µs; 7.77 KB | 3.0852 ± 6.5061 µs; 14.83 KB |
| Cold first-use `BuildColdPredicateContextAndEvaluate` | 5.075 ± 3.923 µs; 18.20 KB | 7.934 ± 6.756 µs; 28.62 KB | 19.633 ± 3.669 µs; 71.83 KB |

The source path currently invokes full catalog identity preparation once per context-builder
construction and once per compilation-key construction. For `Q` contexts and `K` compile calls on
one environment, that is `Q + K` preparations of `O(S log S + L)`, where `L` is serialized
identity length. Environment construction itself prepares none. The BDN object-catalog context
builder row rises from 1.66 KB/op at S=1 to 10.20 KB/op at S=16, and the full context row rises
from 3.02 KB/op to 11.57 KB/op.

The builder-only/full-context timing ratios are approximately 34.1%, 38.9%, and 67.2% for S=1/4/16.
The builder-only measurement includes both identity preparation and builder allocation, so these
ratios conservatively bound that local phase's share of the complete context-construction method.
The timing uncertainty is substantial. This bound applies to CEL context construction; the
whole-analysis/CLI effect is not measured here.

## Pre-implementation effect contract

Record this gate before changing runtime code:

- **Target work:** prepare the full identity once after the immutable environment catalog is
  frozen; reuse its string for each context and compilation key. Warm context/key operations then
  retain `O(1)` identity access, while one environment pays `O(S log S + L)` once. No process-wide
  identity cache is introduced.
- **Success threshold:** preserve the exact identity bytes and catalog isolation; repeated and
  concurrent context/key creation from one environment must receive the same environment-owned
  identity reference. On S=16, warm full-context and public compile-path allocations must stop
  carrying a catalog-sized identity string per operation. The cold first-use workflow at S=1 must
  not regress in total allocated bytes because it replaces two baseline identity preparations
  (compile plus context) with one environment preparation.
- **Kill criterion:** reject the change if identity bytes or cross-catalog compatibility differ,
  if a warm context or compile recreates the environment identity, if S=16 warm allocations retain
  the catalog-sized per-call identity cost, or if the measured S=1 cold first-use operation
  allocates more than its baseline without an offset in the same one-context/one-compile workflow.
- **Expected cold/warm trade-off:** `BuildFullEnvironment` alone will now perform and retain one
  identity preparation. The complete cold first-use operation should replace two preparations by
  one; warm reuse should remove the repeated catalog serialization/allocation from every later
  context and compile. The number of retained bytes is not measured; the expected lifetime state is
  one identity string per immutable environment.
- **Expected full-context bound:** for baseline phase share `p` and measured local builder speedup
  `s`, the maximum gain on the complete warm context operation is bounded by
  `1 / ((1 - p) + p / s)`. The measured post-change builder/context rows will supply `s`; no CEL
  evaluator timer that begins after context creation is used as the end-to-end denominator.

## After-change measurements

The after run used the same host, S values, fixture shape, BenchmarkDotNet version, and ShortRun
settings. Production changes are in this issue branch; the raw BDN summary CSVs are retained next
to this report.

| Measurement | S=1 | S=4 | S=16 |
|---|---:|---:|---:|
| Cold `BuildFullEnvironment` | 1.305 ± 0.648 µs; 5.87 KB | 3.700 ± 5.553 µs; 14.79 KB | 13.602 ± 7.458 µs; 50.95 KB |
| Warm full `BuildContext_StableHandles` | 525.31 ± 245.19 ns; 1.49 KB | 517.98 ± 828.43 ns; 1.49 KB | 534.81 ± 484.64 ns; 1.49 KB |
| Warm `ConstructBuilderOnly_WithObjectCatalog` | 12.08 ± 8.84 ns; 128 B | 14.19 ± 57.12 ns; 128 B | 15.00 ± 15.20 ns; 128 B |
| Raw `ConstructKeyIsolated` | 251.2 ± 362.6 ns; 1.79 KB | 562.6 ± 1,897.5 ns; 3.28 KB | 1.744 ± 5.439 µs; 10.34 KB |
| Warm public `CompilePredicate` returning its key | 1.488 ± 0.695 µs; 4.75 KB | 1.515 ± 1.242 µs; 4.75 KB | 1.515 ± 0.871 µs; 4.75 KB |
| Cold first-use `BuildColdPredicateContextAndEvaluate` | 4.683 ± 2.901 µs; 16.68 KB | 8.097 ± 4.604 µs; 25.60 KB | 16.567 ± 6.156 µs; 61.76 KB |

### Actual effect and variance

- Warm builder allocation is now 128 B at all three catalog sizes, down from 1.66/3.15/10.20 KB.
- Full warm context allocation is now 1.49 KB at all sizes, down from 3.02/4.52/11.57 KB.
- The real warm `CompilePredicate` path is now 4.75 KB at all sizes, down from 6.28/7.77/14.83 KB. The raw isolated-key control remains unchanged, as expected, because it directly calls the identity routine.
- Cold environment construction now carries the one-time identity allocation: +1.54/+3.03/+10.09 KB at S=1/4/16. The complete cold first-use workflow instead drops by 1.52/3.02/10.07 KB because the base computed identity separately for the key and context.
- The warm full-context means changed from 737.8/1,445.8/2,925.2 ns to 525.31/517.98/534.81 ns. A pre-change builder-share/Amdahl projection from the ShortRun means predicted at most about 1.48x/1.61x/3.00x for the full context method; the observed mean ratios are about 1.40x/2.79x/5.47x. Those samples do not align well enough to claim a stable latency bound: the 99.9% error intervals are very wide, and some after intervals span zero. Treat timings as directional only. The allocation trend and identity-reference tests are the durable evidence; no overall Core-analysis or CLI speedup is claimed.
- Retained/peak heap bytes remain not measured. The implementation retains one identity string on each immutable environment and introduces no static or process-wide cache.

The cold first-use allocation and exact catalog tests pass the pre-implementation gate. The source now has one production call to `ComputeEnvironmentIdentity`, in `CelEnvironment` construction after the environment receives its frozen catalog. Repeated and concurrent context builders, plus repeated compilation keys, reference that same string. Catalog-specific identities still differ and cross-catalog evaluation still reports `SchemaMismatch`.

Warm and cold after commands:

```powershell
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildFullEnvironment*' '*ContextConstructionBenchmarks.BuildContext_StableHandles*' '*ContextConstructionBenchmarks.ConstructBuilderOnly_WithObjectCatalog*' '*CacheIdentityBenchmarks.ConstructKeyIsolated*' '*CacheIdentityBenchmarks.CreateKey_ViaCompilePredicate*' --job short --allStats --artifacts 'BenchmarkDotNet.Artifacts/issue-1137-after-S1-S4-S16'
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildColdPredicateContextAndEvaluate*' --job short --allStats --artifacts 'BenchmarkDotNet.Artifacts/issue-1137-after-cold-first-use'
```

Raw summary CSVs: [before warm context](before-warm-context.csv), [after warm context](after-warm-context.csv),
[before warm key](before-warm-key.csv), [after warm key](after-warm-key.csv),
[before environment](before-environment.csv), [after environment](after-environment.csv),
[before cold first use](before-cold-first-use.csv), [after cold first use](after-cold-first-use.csv).
