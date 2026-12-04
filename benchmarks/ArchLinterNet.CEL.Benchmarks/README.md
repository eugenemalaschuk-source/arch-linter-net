# ArchLinterNet.CEL.Benchmarks

BenchmarkDotNet suite for `ArchLinterNet.CEL` (#168). Optional — not part of `make acceptance` or
`make test`. BenchmarkDotNet iterates until statistically stable, which takes minutes per class;
running it inside the normal acceptance gate would make CI slow and non-deterministic.

See [RESULTS.md](RESULTS.md) for the recorded baseline run (hardware/runtime, per-class results,
allocation findings, and conclusions feeding #330/#163).

## Running

```
make benchmark-cel                                   # run every benchmark class
make benchmark-cel BENCHMARK_FILTER='*EvaluationBenchmarks*'  # run one class
```

Equivalent direct invocation:

```
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*'
```

A `-c Release` build is required — BenchmarkDotNet refuses to run unoptimized builds by default.

## What each class measures

| Class | Scope |
|---|---|
| `EnvironmentConstructionBenchmarks` | One-time context-schema, object-schema, and `CelEnvironment` construction/freeze cost. |
| `PipelineStageBenchmarks` | Tokenize/parse/bind measured individually, using `InternalsVisibleTo`-granted access to the internal pipeline stages (see `ArchLinterNet.CEL.csproj`). Isolates costs the public `CompilePredicate`/`Compile` API only reports combined. |
| `CompilationBenchmarks` | The full public compilation pipeline via `CompilePredicate`/`Compile`; predicate vs. general-expression overhead; failing-compilation diagnostic overhead. |
| `ContextConstructionBenchmarks` | Stable-handle vs. name-based `Set()`; context construction with and without the object-schema catalog; isolated `CelEvaluationContextBuilder`-construction-only cost (separate from `Set()`/`Build()`). |
| `EvaluationBenchmarks` | Compile-once/evaluate-many repeated evaluation, broken out by operator/built-in category (string, list, map, comparison, boolean) and by explicit vs. environment-ceiling limits. |
| `HighVolumeEvaluationBenchmarks` | One compiled predicate evaluated across a parameterized batch of independent pre-built contexts (100 / 1,000 / 10,000, `[Params]`) in a single measured call per size — surfaces GC pressure (allocation, Gen0/Gen1 counts) at selector-like scale, and across three sizes rather than one, so the scaling behavior (linear or not) is actually measured instead of assumed. |
| `CacheIdentityBenchmarks` | `CelCompilationKey` creation/equality/hashing (including an internal-access-isolated construction-only benchmark), and a caller-owned `Dictionary` cache hit vs. full miss-and-populate pattern (the library holds no process-global cache by design). |
| `ConcurrencyBenchmarks` | Sequential vs. concurrent (`Parallel.For`) evaluation of one immutable compiled predicate across independent, per-task evaluation contexts. |
| `ApiScenarioBenchmarks` | Deterministic, self-calibrating `BudgetExceeded` and `SchemaMismatch` diagnostic paths, and the safe-default `Evaluate(context)` overload vs. the explicit-limits overload. |

### Object-catalog identity scale

The environment, context-construction, and cache-identity classes parameterize the immutable
object-schema catalog at `S=1/4/16` entries. The catalog keeps a fixed five-member schema shape per
entry; the first entry is the `assembly` type used by the representative source/target context,
while additional uniquely named entries remain unused by the expression. This changes catalog
cardinality and serialized identity length without changing the context's variable count or the
per-entry member count.

Use the existing methods together to separate cold environment setup, warm full context creation,
builder construction, the isolated raw-key construction baseline, and the real public compile path
that returns its `CompilationKey`:

```
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildFullEnvironment*' '*EnvironmentConstructionBenchmarks.BuildColdPredicateContextAndEvaluate*' '*ContextConstructionBenchmarks.BuildContext_StableHandles*' '*ContextConstructionBenchmarks.ConstructBuilderOnly_WithObjectCatalog*' '*CacheIdentityBenchmarks.ConstructKeyIsolated*' '*CacheIdentityBenchmarks.CreateKey_ViaCompilePredicate*' --job short
```

`BuildContext_StableHandles` includes builder creation, both typed `Set()` calls, and `Build()`;
its values and environment are prepared outside the timed method. The public compile measurement
uses the prebuilt environment for each operation and returns the real key from
`CompilePredicate`; it includes tokenization, parsing, and binding. `ConstructKeyIsolated` remains a
raw identity/key-construction comparator and directly calls the internal identity method, so the
public compile-path row is the relevant end-to-end compilation comparison when implementation
details change. All rows use the existing `MemoryDiagnoser` for per-operation allocations and GC
counts; this suite does not measure retained or peak heap memory.

`EnvironmentConstructionBenchmarks.BuildColdPredicateContextAndEvaluate` measures one complete
first-use workflow per operation: a fresh S-sized environment, public `CompilePredicate`, full
source/target value and context construction, then one evaluation whose result is returned to
BenchmarkDotNet. Filter to this method alone to capture the cold end-to-end baseline across the
three catalog sizes:

```
dotnet run -c Release --project benchmarks/ArchLinterNet.CEL.Benchmarks -- --filter '*EnvironmentConstructionBenchmarks.BuildColdPredicateContextAndEvaluate*' --job short --allStats
```

## Design constraints this suite follows

- Every scenario benchmark uses the same public safe API real consumers use
  (`CelEnvironment`, `CelCompiledPredicate`/`CelCompiledExpression`, `CelEvaluationContextBuilder`).
  Two benchmarks are the exception, and only to isolate internal-stage cost the public API
  deliberately does not expose separately: `PipelineStageBenchmarks` (tokenize/parse/bind measured
  individually) and `CacheIdentityBenchmarks.ConstructKeyIsolated` (cache-key construction measured
  without a full compile, using the internal `CelCompilationKey` constructor and internal identity
  methods) — see each type's/method's remarks.
- No wall-clock assertions gate CI; this project produces measurements, not pass/fail checks.
- No *direct* `ArchLinterNet.Core`, YAML, Roslyn, or architecture-policy dependency — only
  `ArchLinterNet.CEL` and `BenchmarkDotNet`, enforced by
  `CelBenchmarksProjectDependencyTests.BenchmarksProject_ReferencesOnlyCelAndBenchmarkDotNet`.
  BenchmarkDotNet 0.14.0 itself transitively depends on `Microsoft.CodeAnalysis.CSharp` (Roslyn) for
  its own internal benchmark-harness generation — inherent to using the tool this suite is built on,
  not a Roslyn dependency any CEL benchmark or test code introduces or calls into. A second guard
  test, `BenchmarksProject_RoslynIsOnlyReachableThroughBenchmarkDotNet`, verifies every
  `Microsoft.CodeAnalysis*` package in the resolved dependency graph is reachable only through
  BenchmarkDotNet's own dependency tree, so a future dependency change that introduced Roslyn some
  other way would fail this test rather than pass silently.
- Budget-exhaustion and schema-mismatch benchmarks are deterministic by construction: the
  budget-exhaustion cost ceiling is self-calibrating, not a hardcoded copy of `CelEvaluator`'s cost
  math — `ApiScenarioBenchmarks.SetupBudgetExhaustion` derives the real per-comparison cost from a
  live `MaxCostUnits=1` probe's `BudgetExceeded` diagnostic (which `CelEvaluator`'s private cost
  constants cannot be referenced from directly, even with `InternalsVisibleTo`), then calibrates the
  actual scenario to fail after roughly 200 of 256 haystack elements and asserts at setup time that
  it still does — proving the failure genuinely depends on haystack length, not just the first
  comparison, and staying correct even if `CelEvaluator`'s cost model changes. The schema-mismatch
  context is built from a structurally different schema. Neither depends on chance or timing.
- A caller-owned cache keyed by source text (see `CacheIdentityBenchmarks.SourceKeyedCacheHit`/
  `SourceKeyedCacheMissAndPopulate`) is safe only *within one compilation kind*: one `CelEnvironment`
  fixes schema/profile/limits, but not the choice between `CompilePredicate` and `Compile` — the
  same source text compiled both ways produces different results
  (`CelCompiledPredicate`/`CelCompiledExpression`, tracked as `CelCompilationKey.RequiredResultType`).
  A single cache must therefore either use a distinct typed dictionary per compilation kind (as
  `CacheIdentityBenchmarks` does — `Dictionary<string, CelCompiledPredicate>`, which cannot silently
  hold a `Compile()` result) or key by `(source, requiredResultType)` if a caller genuinely needs one
  shared cache for both.
