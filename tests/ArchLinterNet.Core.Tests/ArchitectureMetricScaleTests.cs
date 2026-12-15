using System.Collections;
using System.Diagnostics;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.Model;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
[NonParallelizable]
public sealed class ArchitectureMetricScaleTests
{
    [Test]
    [Explicit("Captures environment-dependent metric evaluation measurements for issue #1135.")]
    public void MeasureMetricEvaluationScale()
    {
        foreach (int size in new[] { 16, 32, 64 })
            foreach (int count in new[] { 1, 8, 32 })
            {
                using ArchitectureAnalysisContext context = new(
                    Path.GetTempPath(), [typeof(ArchitectureMetricScaleTests).Assembly], [], []);
                ArchitectureTopology topology = CreateTopology(size);
                var session = new ArchitectureAnalysisSession(
                    context, new ArchitectureContractDocument { Name = "metric-scale", Topology = topology }, null, false, null);
                ArchitectureTopologyObservedSubject[] subjects = Enumerable.Range(0, size)
                    .Select(i => new ArchitectureTopologyObservedSubject($"id-{i}", $"A{i}", $"A{i}", $"A{i}",
                        CanonicalAssemblyIdentity: $"canonical-{i}"))
                    .ToArray();
                ArchitectureTopologyObservedDependency[] edges = Enumerable.Range(0, size)
                    .Select(i => new ArchitectureTopologyObservedDependency($"id-{i}", $"id-{(i + 1) % size}", $"edge-{i}"))
                    .ToArray();
                ArchitectureTopologyEvaluator.Result projection = ArchitectureTopologyEvaluator.Evaluate(
                    session, topology, subjects, edges);
                ArchitectureMetricDefinition[] metrics = Enumerable.Range(0, count)
                    .Select(i => new ArchitectureMetricDefinition
                    {
                        Id = $"metric-{i:D3}",
                        Kind = i % 2 == 0 ? ArchitectureMetricKinds.OutgoingComponentCount : ArchitectureMetricKinds.IncomingComponentCount,
                        TopologyNode = $"node-{i % size}",
                    }).ToArray();
                ArchitectureMetricEvaluator.Evaluate(session, metrics, projection);
                long retainedBefore = GC.GetTotalMemory(true);
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                Stopwatch timer = Stopwatch.StartNew();
                ArchitectureMetricMeasurementOutcome result = ArchitectureMetricEvaluator.Evaluate(session, metrics, projection);
                timer.Stop();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                long retained = GC.GetTotalMemory(true) - retainedBefore;
                Assert.That(result.Measurements.Count, Is.EqualTo(count));
                TestContext.Out.WriteLine(
                    $"V={size} E={size} M={count} elapsed_ms={timer.Elapsed.TotalMilliseconds:F3} allocated_bytes={allocated} retained_delta_bytes={retained}");
                GC.KeepAlive(result);
            }
    }

    [TestCase(16)]
    [TestCase(32)]
    [TestCase(64)]
    public void FullFactPassesRemainBoundedAsMetricCountGrows(int size)
    {
        using ArchitectureAnalysisContext context = new(
            Path.GetTempPath(), [typeof(ArchitectureMetricScaleTests).Assembly], [], []);
        ArchitectureTopology topology = CreateTopology(size);
        var session = new ArchitectureAnalysisSession(
            context, new ArchitectureContractDocument { Name = "metric-scale", Topology = topology }, null, false, null);
        ArchitectureTopologyObservedSubject[] subjects = Enumerable.Range(0, size)
            .Select(i => new ArchitectureTopologyObservedSubject($"id-{i}", $"A{i}", $"A{i}", $"A{i}",
                CanonicalAssemblyIdentity: $"canonical-{i}")).ToArray();
        ArchitectureTopologyObservedDependency[] edges = Enumerable.Range(0, size)
            .Select(i => new ArchitectureTopologyObservedDependency($"id-{i}", $"id-{(i + 1) % size}", $"edge-{i}"))
            .ToArray();
        ArchitectureTopologyEvaluator.Result result = ArchitectureTopologyEvaluator.Evaluate(session, topology, subjects, edges);
        var classifications = new CountingList<ArchitectureTopologyEvaluator.SubjectClassification>(result.FactProjection!.Classifications);
        var dependencies = new CountingList<ArchitectureTopologyObservedDependency>(result.FactProjection.Dependencies);
        result = result with { FactProjection = result.FactProjection with { Classifications = classifications, Dependencies = dependencies } };

        foreach (int count in new[] { 1, 8, 32 })
        {
            classifications.Passes = 0;
            dependencies.Passes = 0;
            ArchitectureMetricDefinition[] metrics = Enumerable.Range(0, count).Select(i => new ArchitectureMetricDefinition
            {
                Id = $"metric-{i:D3}",
                Kind = i % 2 == 0 ? ArchitectureMetricKinds.OutgoingComponentCount : ArchitectureMetricKinds.IncomingComponentCount,
                TopologyNode = $"node-{i % size}",
            }).ToArray();
            var measured = ArchitectureMetricEvaluator.Evaluate(session, metrics, result);
            Assert.That(classifications.Passes, Is.LessThanOrEqualTo(4));
            Assert.That(dependencies.Passes, Is.LessThanOrEqualTo(2));
            foreach (ArchitectureMetricMeasurement measurement in measured.Measurements)
            {
                int i = int.Parse(measurement.Id["metric-".Length..]);
                int node = i % size;
                int other = i % 2 == 0 ? (node + 1) % size : (node + size - 1) % size;
                Assert.That(measurement.Contributors, Is.EqualTo(new[] { $"node-{other}" }));
                Assert.That(measurement.Value, Is.EqualTo(1));
            }
        }
    }

    [Test]
    public void MultipleNodeMembershipPreservesApplicabilityAcrossSharedEvaluation()
    {
        using ArchitectureAnalysisContext context = new(
            Path.GetTempPath(), [typeof(ArchitectureMetricScaleTests).Assembly], [], []);
        ArchitectureTopology topology = CreateTopology(3);
        topology.Nodes[1].Mappings.Add(new ArchitectureTopologySubjectSelector { Assembly = "A0" });
        var session = new ArchitectureAnalysisSession(
            context, new ArchitectureContractDocument { Name = "metric-overlap", Topology = topology }, null, false, null);
        var subjects = Enumerable.Range(0, 3).Select(i =>
            new ArchitectureTopologyObservedSubject($"id-{i}", $"A{i}", $"A{i}", $"A{i}",
                CanonicalAssemblyIdentity: $"canonical-{i}")).ToArray();
        var edges = Enumerable.Range(0, 3).Select(i =>
            new ArchitectureTopologyObservedDependency($"id-{i}", $"id-{(i + 1) % 3}", $"edge-{i}")).ToArray();
        var projection = ArchitectureTopologyEvaluator.Evaluate(session, topology, subjects, edges);
        ArchitectureMetricDefinition[] definitions = Enumerable.Range(0, 6).Select(i => new ArchitectureMetricDefinition
        {
            Id = $"metric-{i}",
            Kind = i < 3 ? ArchitectureMetricKinds.OutgoingComponentCount : ArchitectureMetricKinds.IncomingComponentCount,
            TopologyNode = $"node-{i % 3}",
        }).ToArray();

        var combined = ArchitectureMetricEvaluator.Evaluate(session, definitions, projection);
        foreach (var definition in definitions)
        {
            var single = ArchitectureMetricEvaluator.Evaluate(session, [definition], projection);
            var actual = combined.Measurements.Single(m => m.Id == definition.Id);
            var expected = single.Measurements.Single();
            Assert.That((actual.Id, actual.Kind, actual.NativeSubject, actual.Unit, actual.EffectiveScope, actual.State, actual.Value),
                Is.EqualTo((expected.Id, expected.Kind, expected.NativeSubject, expected.Unit, expected.EffectiveScope, expected.State, expected.Value)));
            Assert.That(actual.Contributors, Is.EqualTo(expected.Contributors));
            Assert.That(combined.ApplicabilityRecords.Single(r => r.ControlIdentity == definition.Id).Reasons.Select(r => r.Code),
                Is.EqualTo(single.ApplicabilityRecords.Single().Reasons.Select(r => r.Code)));
            if (definition.TopologyNode is "node-0" or "node-1")
                Assert.That(actual.IsUnassessable, Is.True);
        }
    }

    [Test]
    public void ExternalFactsArePreparedOnceForRepeatedScopes()
    {
        Type source = typeof(ArchitectureMetricScaleTests);
        string assembly = source.Assembly.GetName().Name!;
        ArchitectureTopology topology = new()
        {
            Mode = "partial",
            SubjectKind = "assembly",
            Scope = new ArchitectureTopologyScope
            {
                Selectors = [new ArchitectureTopologySubjectSelector { Assembly = assembly }],
            },
            Nodes = [new ArchitectureTopologyNode
            {
                Id = "selected",
                Mappings = [new ArchitectureTopologySubjectSelector { Assembly = assembly }],
            }],
        };
        using ArchitectureAnalysisContext context = new(Path.GetTempPath(), [source.Assembly], [], []);
        var session = new ArchitectureAnalysisSession(
            context, new ArchitectureContractDocument { Name = "external-scale", Topology = topology }, null, false, null);
        var projection = ArchitectureTopologyMetricObserver.Project(session, topology);
        var facts = new CountingList<ArchitectureExternalDependencyFact>(Enumerable.Range(0, 64)
            .Select(i => new ArchitectureExternalDependencyFact(source, $"target-{i}", $"group-{i % 4}")).ToArray());
        var prepared = new ArchitectureExternalDependencyMetricCalculator.Prepared(session, projection, facts, null);
        for (int i = 0; i < 32; i++)
        {
            var evidence = prepared.Calculate("selected");
            Assert.That(evidence.Contributors.Distinct().Order(), Is.EqualTo(new[] { "group-0", "group-1", "group-2", "group-3" }));
            Assert.That(prepared.Calculate("other").Contributors, Is.Empty);
        }
        Assert.That(facts.Passes, Is.EqualTo(1));
        var incomplete = new ArchitectureExternalDependencyMetricCalculator.Prepared(session, projection, facts, new HashSet<Type> { source });
        Assert.That(incomplete.Calculate("selected").ReasonCodes, Does.Contain(ArchitectureApplicabilityReasonCodes.MissingRequiredInput));
        Assert.That(incomplete.Calculate("other").ReasonCodes, Is.Empty);
    }

    private sealed class CountingList<T>(IReadOnlyList<T> items) : IReadOnlyList<T>
    {
        public int Passes { get; set; }
        public int Count => items.Count;
        public T this[int index] => items[index];
        public IEnumerator<T> GetEnumerator()
        {
            Passes++;
            return items.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static ArchitectureTopology CreateTopology(int size) => new()
    {
        Mode = "partial",
        SubjectKind = "assembly",
        Scope = new ArchitectureTopologyScope
        {
            Selectors = Enumerable.Range(0, size)
                .Select(i => new ArchitectureTopologySubjectSelector { Assembly = $"A{i}" }).ToList(),
        },
        Nodes = Enumerable.Range(0, size).Select(i => new ArchitectureTopologyNode
        {
            Id = $"node-{i}",
            Mappings = [new ArchitectureTopologySubjectSelector { Assembly = $"A{i}" }],
        }).ToList(),
    };
}
