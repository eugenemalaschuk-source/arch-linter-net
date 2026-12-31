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
        using var beforeDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceDirectory, "before.json")));
        using var afterDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceDirectory, "after.json")));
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

    [Test]
    public void SerializedEvidencePreservesEveryWorkloadAndSampleValue()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        string evidenceDirectory = Path.Combine(
            repositoryRoot,
            "docs",
            "internal",
            "large-solution-benchmarking",
            "evidence",
            "issue-1140");
        string[] expectedWorkloadIds =
        [
            "synthetic-history-cochange-dense-large",
            "synthetic-history-cochange-dense-medium",
            "synthetic-history-cochange-dense-small",
            "synthetic-history-cochange-disconnected-large",
            "synthetic-history-cochange-disconnected-medium",
            "synthetic-history-cochange-disconnected-small"
        ];

        foreach ((string stage, string fileName) in new[]
        {
            ("before", "before.json"),
            ("after", "after.json")
        })
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidenceDirectory, fileName)));
            JsonElement evidence = document.RootElement;
            Assert.That(evidence.GetProperty("captureStage").GetString(), Is.EqualTo(stage));
            JsonElement[] workloads = evidence.GetProperty("workloads").EnumerateArray().ToArray();
            Assert.That(
                workloads.Select(static workload => workload.GetProperty("workloadId").GetString()),
                Is.EquivalentTo(expectedWorkloadIds),
                stage);

            foreach (JsonElement workload in workloads)
            {
                string workloadId = workload.GetProperty("workloadId").GetString()!;
                string family = workload.GetProperty("family").GetString()!;
                JsonElement dimensions = workload.GetProperty("dimensions");
                int edgeCount = dimensions.GetProperty("edge_count").GetInt32();
                int componentCount = dimensions.GetProperty("component_count").GetInt32();
                long expectedVisits = stage == "before" && family == "co_change_disconnected_components"
                    ? checked((long)edgeCount * componentCount)
                    : edgeCount;

                Assert.That(family, Is.AnyOf("co_change_dense_component", "co_change_disconnected_components"), workloadId);
                _ = AssertSha256(workload, "catalogInputSha256", workloadId);
                _ = AssertSha256(workload, "catalogExpectedShapeSha256", workloadId);
                Assert.That(workload.GetProperty("edgeCount").GetInt32(), Is.EqualTo(edgeCount), workloadId);
                Assert.That(workload.GetProperty("componentCount").GetInt32(), Is.EqualTo(componentCount), workloadId);

                string canonicalClusterSha256 = AssertSha256(workload, "canonicalClusterSha256", workloadId);
                AssertWorkloadMeasurements(workload, expectedVisits, canonicalClusterSha256, workloadId);
            }
        }
    }

    private static Dictionary<string, JsonElement> IndexWorkloads(JsonElement evidence)
    {
        return evidence.GetProperty("workloads")
            .EnumerateArray()
            .ToDictionary(
                static workload => workload.GetProperty("workloadId").GetString()
                    ?? throw new JsonException("Benchmark evidence workload is missing its ID."),
                static workload => workload,
                StringComparer.Ordinal);
    }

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

    private static void AssertWorkloadMeasurements(
        JsonElement workload,
        long expectedVisits,
        string canonicalClusterSha256,
        string workloadId)
    {
        Assert.That(workload.GetProperty("clusterEdgeVisitCount").GetInt64(), Is.EqualTo(expectedVisits), workloadId);
        JsonElement[] samples = workload.GetProperty("samples").EnumerateArray().ToArray();
        Assert.That(samples, Has.Length.EqualTo(SampleCount), workloadId);

        decimal[] unobservedBuildMilliseconds = new decimal[SampleCount];
        decimal[] observedBuildMilliseconds = new decimal[SampleCount];
        decimal[] clusterBuildMilliseconds = new decimal[SampleCount];
        decimal[] observerOverheads = new decimal[SampleCount];
        for (int ordinal = 0; ordinal < samples.Length; ordinal++)
        {
            JsonElement sample = samples[ordinal];
            decimal unobservedMilliseconds = sample.GetProperty("unobservedBuildMilliseconds").GetDecimal();
            decimal observedMilliseconds = sample.GetProperty("observedBuildMilliseconds").GetDecimal();
            decimal clusterMilliseconds = sample.GetProperty("clusterBuildMilliseconds").GetDecimal();
            decimal observerOverhead = sample.GetProperty("pairedObservedMinusUnobservedGraphBuildMilliseconds").GetDecimal();

            Assert.That(sample.GetProperty("sampleNumber").GetInt32(), Is.EqualTo(ordinal + 1), workloadId);
            Assert.That(sample.GetProperty("observedRunFirst").GetBoolean(), Is.EqualTo(ordinal % 2 == 1), workloadId);
            Assert.That(unobservedMilliseconds, Is.GreaterThanOrEqualTo(0m), workloadId);
            Assert.That(sample.GetProperty("unobservedAllocatedBytes").GetInt64(), Is.GreaterThan(0), workloadId);
            _ = sample.GetProperty("unobservedRetainedManagedHeapDeltaBytes").GetInt64();
            Assert.That(observedMilliseconds, Is.GreaterThanOrEqualTo(0m), workloadId);
            Assert.That(clusterMilliseconds, Is.GreaterThanOrEqualTo(0m), workloadId);
            Assert.That(sample.GetProperty("coChangeClusterEdgeVisits").GetInt64(), Is.EqualTo(expectedVisits), workloadId);
            Assert.That(sample.GetProperty("observedAllocatedBytes").GetInt64(), Is.GreaterThan(0), workloadId);
            _ = sample.GetProperty("observedRetainedManagedHeapDeltaBytes").GetInt64();
            Assert.That(observerOverhead, Is.EqualTo(observedMilliseconds - unobservedMilliseconds), workloadId);
            Assert.That(sample.GetProperty("canonicalClusterSha256").GetString(), Is.EqualTo(canonicalClusterSha256), workloadId);

            unobservedBuildMilliseconds[ordinal] = unobservedMilliseconds;
            observedBuildMilliseconds[ordinal] = observedMilliseconds;
            clusterBuildMilliseconds[ordinal] = clusterMilliseconds;
            observerOverheads[ordinal] = observerOverhead;
        }

        decimal medianUnobservedBuild = Median(unobservedBuildMilliseconds);
        decimal medianObservedBuild = Median(observedBuildMilliseconds);
        decimal medianClusterBuild = Median(clusterBuildMilliseconds);
        decimal medianObserverOverhead = Median(observerOverheads);
        Assert.That(workload.GetProperty("medianUnobservedGraphBuildMilliseconds").GetDecimal(), Is.EqualTo(medianUnobservedBuild), workloadId);
        Assert.That(workload.GetProperty("medianObservedGraphBuildMilliseconds").GetDecimal(), Is.EqualTo(medianObservedBuild), workloadId);
        Assert.That(workload.GetProperty("medianClusterBuildMilliseconds").GetDecimal(), Is.EqualTo(medianClusterBuild), workloadId);
        Assert.That(
            workload.GetProperty("medianPairedObservedMinusUnobservedGraphBuildMilliseconds").GetDecimal(),
            Is.EqualTo(medianObserverOverhead),
            workloadId);

        decimal phaseShare = medianObservedBuild == 0 ? 0 : medianClusterBuild / medianObservedBuild;
        Assert.That(workload.GetProperty("targetPhaseShareOfGraphBuild").GetDecimal(), Is.EqualTo(phaseShare), workloadId);
        JsonElement maximumSpeedup = workload.GetProperty("maximumGraphBuildSpeedupIfClusterPhaseWereZero");
        if (phaseShare >= 1)
        {
            Assert.That(maximumSpeedup.ValueKind, Is.EqualTo(JsonValueKind.Null), workloadId);
        }
        else
        {
            Assert.That(maximumSpeedup.GetDecimal(), Is.EqualTo(1m / (1m - phaseShare)), workloadId);
        }
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] ordered = values.Order().ToArray();
        return ordered[ordered.Length / 2];
    }

    private static string AssertSha256(JsonElement parent, string propertyName, string workloadId)
    {
        string value = parent.GetProperty(propertyName).GetString()!;
        Assert.That(value, Has.Length.EqualTo(64), workloadId);
        Assert.That(value.All(Uri.IsHexDigit), Is.True, workloadId);
        return value;
    }

    private static void AssertDimensionsMatch(
        IReadOnlyDictionary<string, int> expected,
        JsonElement actual,
        string workloadId)
    {
        JsonProperty[] actualDimensions = actual.EnumerateObject()
            .OrderBy(static dimension => dimension.Name, StringComparer.Ordinal)
            .ToArray();
        KeyValuePair<string, int>[] expectedDimensions = expected
            .OrderBy(static dimension => dimension.Key, StringComparer.Ordinal)
            .ToArray();

        Assert.That(actualDimensions.Select(static dimension => dimension.Name),
            Is.EqualTo(expectedDimensions.Select(static dimension => dimension.Key)), workloadId);
        foreach (KeyValuePair<string, int> dimension in expectedDimensions)
        {
            Assert.That(actual.GetProperty(dimension.Key).GetInt32(), Is.EqualTo(dimension.Value), workloadId);
        }
    }
}
