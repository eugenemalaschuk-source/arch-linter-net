using ArchLinterNet.CEL.Benchmarks.Fixtures;
using ArchLinterNet.CEL.Compilation;
using ArchLinterNet.CEL.Evaluation;
using ArchLinterNet.CEL.Profile;
using ArchLinterNet.CEL.Schema;
using BenchmarkDotNet.Attributes;

namespace ArchLinterNet.CEL.Benchmarks;

/// <summary>
/// Measures one-time construction/freeze costs: context schema, object schema, and the immutable
/// <see cref="CelEnvironment"/> that wraps them. These costs are expected to be paid once per
/// process/host lifetime under the compile-once/evaluate-many architecture, so they are reported
/// separately from parsing, binding, and evaluation.
/// </summary>
[MemoryDiagnoser]
public class EnvironmentConstructionBenchmarks
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "ReSharper",
        "UnassignedField.Global",
        Justification = "BenchmarkDotNet assigns [Params] fields through reflection before each benchmark case.")]
    [Params(1, 4, 16)]
    public int ObjectCatalogEntryCount;

    protected EnvironmentConstructionBenchmarks()
    {
    }

    [Benchmark(Description = "Build source/target context schema (2 object-typed variables)")]
    public CelContextSchema BuildContextSchema()
    {
        return BenchmarkFixtures.BuildSourceTargetSchema(out _, out _);
    }

    [Benchmark(Description = "Build the 'assembly' object schema (5 members)")]
    public CelObjectSchema BuildObjectSchema()
    {
        return BenchmarkFixtures.BuildAssemblyObjectSchema();
    }

    [Benchmark(Description = "Build full CelEnvironment (schema + object schema + Build())")]
    public CelEnvironment BuildFullEnvironment()
    {
        return BenchmarkFixtures.BuildEnvironment(ObjectCatalogEntryCount);
    }

    [Benchmark(Description = "Cold workflow: environment + CompilePredicate + full context + Evaluate")]
    public CelEvaluationResult BuildColdPredicateContextAndEvaluate()
    {
        CelEnvironment environment = BenchmarkFixtures.BuildEnvironment(
            ObjectCatalogEntryCount,
            out CelVariable source,
            out CelVariable target);

        CelCompilationResult<CelCompiledPredicate> compilation =
            environment.CompilePredicate(BenchmarkFixtures.RepresentativePredicateSource);
        if (!compilation.IsSuccess || compilation.Program is null)
            throw new InvalidOperationException("The representative CEL predicate must compile successfully.");

        CelEvaluationContext context = BenchmarkFixtures.BuildContextFromValues(
            environment,
            source,
            target,
            BenchmarkFixtures.BuildMatchingSourceValue(),
            BenchmarkFixtures.BuildMatchingTargetValue());

        return compilation.Program.Evaluate(context);
    }

    [Benchmark(Description = "CelEnvironmentBuilder with SafeDefaults limits only, no object schemas")]
    public CelEnvironment BuildMinimalEnvironment()
    {
        CelContextSchema schema = CelContextSchema.CreateBuilder("minimal").Build();
        return CelEnvironment.CreateBuilder(CelProfile.V1)
            .WithContextSchema(schema)
            .Build();
    }
}
