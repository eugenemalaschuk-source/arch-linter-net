using System.Text.Json;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
public sealed class CoChangeClusterEdgeAssignmentEvidenceTests
{
    private const int SampleCount = 9;

    [Test]
    public void BeforeAndAfterEvidencePreserveInputsAndCanonicalClustersWithExpectedWork()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        string evidenceDirectory = Path.Combine(
            repositoryRoot,
            "docs",
            "internal",
            "large-solution-benchmarking",
            "evidence",
            "issue-1140");
        using JsonDocument beforeDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceDirectory, "before.json")));
        using JsonDocument afterDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceDirectory, "after.json")));
        JsonElement before = beforeDocument.RootElement;
        JsonElement after = afterDocument.RootElement;

        Assert.That(before.GetProperty("schemaVersion").GetString(), Is.EqualTo("issue-1140-cochange-cluster-edge-assignment-evidence/v2"));
        Assert.That(after.GetProperty("schemaVersion").GetString(), Is.EqualTo("issue-1140-cochange-cluster-edge-assignment-evidence/v2"));
        Assert.That(before.GetProperty("captureStage").GetString(), Is.EqualTo("before"));
        Assert.That(after.GetProperty("captureStage").GetString(), Is.EqualTo("after"));
        Assert.That(before.GetProperty("sourceRevision").GetString(), Is.Not.EqualTo(after.GetProperty("sourceRevision").GetString()));
        Assert.That(before.GetProperty("runtime").GetString(), Is.EqualTo(after.GetProperty("runtime").GetString()));
        Assert.That(before.GetProperty("os").GetString(), Is.EqualTo(after.GetProperty("os").GetString()));
        Assert.That(before.GetProperty("architecture").GetString(), Is.EqualTo(after.GetProperty("architecture").GetString()));
        Assert.That(
            before.GetProperty("captureHarnessSourceSha256").GetString(),
            Is.EqualTo(after.GetProperty("captureHarnessSourceSha256").GetString()));

        Dictionary<string, JsonElement> beforeWorkloads = IndexWorkloads(before);
        Dictionary<string, JsonElement> afterWorkloads = IndexWorkloads(after);
        Assert.That(beforeWorkloads, Has.Count.EqualTo(6));
        Assert.That(afterWorkloads.Keys, Is.EquivalentTo(beforeWorkloads.Keys));

        foreach ((string workloadId, JsonElement beforeWorkload) in beforeWorkloads)
        {
            JsonElement afterWorkload = afterWorkloads[workloadId];
            string family = beforeWorkload.GetProperty("family").GetString()!;
            int edgeCount = beforeWorkload.GetProperty("edgeCount").GetInt32();
            int componentCount = beforeWorkload.GetProperty("componentCount").GetInt32();
            long expectedBeforeVisits = family == "co_change_disconnected_components"
                ? checked((long)edgeCount * componentCount)
                : edgeCount;

            Assert.That(afterWorkload.GetProperty("family").GetString(), Is.EqualTo(family), workloadId);
            Assert.That(afterWorkload.GetProperty("catalogInputSha256").GetString(), Is.EqualTo(beforeWorkload.GetProperty("catalogInputSha256").GetString()), workloadId);
            Assert.That(afterWorkload.GetProperty("catalogExpectedShapeSha256").GetString(), Is.EqualTo(beforeWorkload.GetProperty("catalogExpectedShapeSha256").GetString()), workloadId);
            Assert.That(afterWorkload.GetProperty("edgeCount").GetInt32(), Is.EqualTo(edgeCount), workloadId);
            Assert.That(afterWorkload.GetProperty("componentCount").GetInt32(), Is.EqualTo(componentCount), workloadId);
            Assert.That(afterWorkload.GetProperty("canonicalClusterSha256").GetString(), Is.EqualTo(beforeWorkload.GetProperty("canonicalClusterSha256").GetString()), workloadId);
            AssertDimensionsMatch(beforeWorkload.GetProperty("dimensions"), afterWorkload.GetProperty("dimensions"), workloadId);
            AssertWorkMeasurements(beforeWorkload, expectedBeforeVisits, workloadId);
            AssertWorkMeasurements(afterWorkload, edgeCount, workloadId);
        }
    }

    private static Dictionary<string, JsonElement> IndexWorkloads(JsonElement evidence)
        => evidence.GetProperty("workloads")
            .EnumerateArray()
            .ToDictionary(
                static workload => workload.GetProperty("workloadId").GetString()
                    ?? throw new JsonException("Benchmark evidence workload is missing its ID."),
                static workload => workload,
                StringComparer.Ordinal);

    private static void AssertDimensionsMatch(JsonElement expected, JsonElement actual, string workloadId)
    {
        JsonProperty[] expectedDimensions = expected.EnumerateObject()
            .OrderBy(static dimension => dimension.Name, StringComparer.Ordinal)
            .ToArray();
        JsonProperty[] actualDimensions = actual.EnumerateObject()
            .OrderBy(static dimension => dimension.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.That(actualDimensions.Select(static dimension => dimension.Name),
            Is.EqualTo(expectedDimensions.Select(static dimension => dimension.Name)), workloadId);
        foreach (JsonProperty dimension in expectedDimensions)
        {
            Assert.That(actual.GetProperty(dimension.Name).GetInt32(), Is.EqualTo(dimension.Value.GetInt32()), workloadId);
        }
    }

    private static void AssertWorkMeasurements(JsonElement workload, long expectedVisits, string workloadId)
    {
        Assert.That(workload.GetProperty("clusterEdgeVisitCount").GetInt64(), Is.EqualTo(expectedVisits), workloadId);
        JsonElement[] samples = workload.GetProperty("samples").EnumerateArray().ToArray();
        Assert.That(samples, Has.Length.EqualTo(SampleCount), workloadId);

        for (int ordinal = 0; ordinal < samples.Length; ordinal++)
        {
            JsonElement sample = samples[ordinal];
            Assert.That(sample.GetProperty("sampleNumber").GetInt32(), Is.EqualTo(ordinal + 1), workloadId);
            Assert.That(sample.GetProperty("observedRunFirst").GetBoolean(), Is.EqualTo(ordinal % 2 == 1), workloadId);
            Assert.That(sample.GetProperty("coChangeClusterEdgeVisits").GetInt64(), Is.EqualTo(expectedVisits), workloadId);
        }

        decimal[] overheads = samples
            .Select(static sample => sample.GetProperty("pairedObservedMinusUnobservedGraphBuildMilliseconds").GetDecimal())
            .Order()
            .ToArray();
        Assert.That(
            workload.GetProperty("medianPairedObservedMinusUnobservedGraphBuildMilliseconds").GetDecimal(),
            Is.EqualTo(overheads[overheads.Length / 2]),
            workloadId);
    }
}
