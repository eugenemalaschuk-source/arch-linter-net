using ArchLinterNet.CEL.Benchmarks;
using ArchLinterNet.CEL.Compilation;
using ArchLinterNet.CEL.Evaluation;
using NUnit.Framework;

namespace ArchLinterNet.CEL.Tests;

[TestFixture]
public sealed class CelBenchmarkFixtureCoverageTests
{
    [TestCase(1)]
    [TestCase(4)]
    [TestCase(16)]
    public void EnvironmentBenchmarks_ExerciseScaledCatalogAndColdWorkflow(int catalogEntryCount)
    {
        EnvironmentConstructionHarness benchmarks = new()
        {
            ObjectCatalogEntryCount = catalogEntryCount,
        };

        Assert.That(benchmarks.BuildContextSchema(), Is.Not.Null);
        Assert.That(benchmarks.BuildObjectSchema(), Is.Not.Null);
        Assert.That(benchmarks.BuildMinimalEnvironment(), Is.Not.Null);

        CelEnvironment environment = benchmarks.BuildFullEnvironment();
        CelEvaluationResult result = benchmarks.BuildColdPredicateContextAndEvaluate();

        Assert.Multiple(() =>
        {
            Assert.That(environment.ObjectSchemas, Has.Count.EqualTo(catalogEntryCount));
            Assert.That(result.IsSuccess, Is.True);
        });
    }

    [TestCase(1)]
    [TestCase(4)]
    [TestCase(16)]
    public void ContextAndIdentityBenchmarks_ExerciseScaledFixture(int catalogEntryCount)
    {
        ContextConstructionBenchmarks contextBenchmarks = new()
        {
            ObjectCatalogEntryCount = catalogEntryCount,
        };
        contextBenchmarks.Setup();
        CelEvaluationContext context = contextBenchmarks.BuildContext_StableHandles();
        CelEvaluationContextBuilder builder = contextBenchmarks.ConstructBuilderOnly_WithObjectCatalog();

        CacheIdentityBenchmarks identityBenchmarks = new()
        {
            ObjectCatalogEntryCount = catalogEntryCount,
        };
        identityBenchmarks.Setup();
        CelCompilationKey publicKey = identityBenchmarks.CreateKey_ViaCompilePredicate();
        CelCompilationKey rawKey = identityBenchmarks.ConstructKeyIsolated();

        Assert.Multiple(() =>
        {
            Assert.That(context, Is.Not.Null);
            Assert.That(builder, Is.Not.Null);
            Assert.That(publicKey, Is.EqualTo(rawKey));
        });
    }

    private sealed class EnvironmentConstructionHarness() : EnvironmentConstructionBenchmarks
    {
    }
}
