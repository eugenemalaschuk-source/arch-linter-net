using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Model;

namespace ArchLinterNet.Core.Execution;

// Scoped to one measurement. Keep membership and edge indexes separate from
// metric-specific contributor aggregation.
internal sealed class ArchitectureMetricFactIndex
{
    private readonly ArchitectureTopologyEvaluator.Projection _topology;
    private readonly HashSet<string> _outgoingNodes;
    private readonly HashSet<string> _incomingNodes;
    private readonly Dictionary<string, ArchitectureTopologyEvaluator.SubjectClassification[]> _byNode;
    private readonly Lazy<ILookup<string, ArchitectureTopologyEvaluator.SubjectClassification>> _byIdentity;
    private readonly Lazy<Dictionary<string, ArchitectureTopologyEvaluator.SubjectClassification>> _classes;
    private readonly Lazy<Dictionary<string, HashSet<string>>> _assemblyNodes;
    private readonly Lazy<ILookup<string, ArchitectureTopologyObservedDependency>> _outgoing;
    private readonly Lazy<ILookup<string, ArchitectureTopologyObservedDependency>> _incoming;
    private readonly Lazy<HashSet<string>> _incompleteNodes;
    private readonly Lazy<bool> _hasIncompleteMappedSource;

    internal ArchitectureMetricFactIndex(
        ArchitectureTopologyEvaluator.Projection topology,
        IReadOnlyCollection<ArchitectureMetricDefinition> definitions)
    {
        _topology = topology;
        _outgoingNodes = definitions.Where(d => d.Kind == ArchitectureMetricKinds.OutgoingComponentCount)
            .Select(d => d.TopologyNode ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        _incomingNodes = definitions.Where(d => d.Kind == ArchitectureMetricKinds.IncomingComponentCount)
            .Select(d => d.TopologyNode ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        HashSet<string> requestedNodes = definitions
            .Select(d => d.TopologyNode ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        _byNode = topology.Classifications
            .SelectMany(c => c.NodeIds.Where(requestedNodes.Contains).Distinct(StringComparer.Ordinal).Select(node => (node, c)))
            .GroupBy(pair => pair.node, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(pair => pair.c).ToArray(), StringComparer.Ordinal);
        _byIdentity = new(() => topology.Classifications.ToLookup(c => c.Subject.Identity, StringComparer.Ordinal));
        _classes = new(() => topology.Classifications.ToDictionary(c => c.Subject.Identity, StringComparer.Ordinal));
        _assemblyNodes = new(() => topology.Classifications
            .GroupBy(c => c.Subject.Assembly, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(c => c.NodeIds).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal));
        _outgoing = new(() => IndexDependencies(outgoing: true));
        _incoming = new(() => IndexDependencies(outgoing: false));
        _incompleteNodes = new(() => topology.IncompleteDependencySourceIdentities
            .Where(_classes.Value.ContainsKey)
            .Select(id => _classes.Value[id])
            .Where(c => c.Disposition == ArchitectureTopologyEvaluator.Disposition.Mapped)
            .SelectMany(c => c.NodeIds)
            .ToHashSet(StringComparer.Ordinal));
        _hasIncompleteMappedSource = new(() => topology.IncompleteDependencySourceIdentities.Any(id =>
            _classes.Value.TryGetValue(id, out var c) && c.Disposition == ArchitectureTopologyEvaluator.Disposition.Mapped));
    }

    internal IReadOnlyDictionary<string, ArchitectureTopologyEvaluator.SubjectClassification> Classes => _classes.Value;

    internal ArchitectureTopologyEvaluator.SubjectClassification[] ForNode(string node) =>
        _byNode.TryGetValue(node, out var result) ? result : [];

    internal IEnumerable<ArchitectureTopologyObservedDependency> Dependencies(string node, bool outgoing) =>
        (outgoing ? _outgoing.Value : _incoming.Value)[node];

    internal bool HasIncompleteRelations(string node, bool outgoing) =>
        outgoing ? _incompleteNodes.Value.Contains(node) : _hasIncompleteMappedSource.Value;

    internal bool CouldSelectAssembly(string? assembly, string node) =>
        !string.IsNullOrEmpty(assembly) && _assemblyNodes.Value.TryGetValue(assembly, out var nodes) && nodes.Contains(node);

    internal IEnumerable<ArchitectureTopologyEvaluator.SubjectClassification> ForIdentity(string identity) => _byIdentity.Value[identity];

    private ILookup<string, ArchitectureTopologyObservedDependency> IndexDependencies(bool outgoing)
    {
        var entries = new List<(string Node, ArchitectureTopologyObservedDependency Dependency)>();
        foreach (ArchitectureTopologyObservedDependency dependency in _topology.Dependencies)
        {
            string identity = outgoing ? dependency.SourceIdentity : dependency.TargetIdentity;
            string? assembly = outgoing ? dependency.SourceAssemblyName : dependency.TargetAssemblyName;
            var binding = outgoing ? dependency.SourceBinding : dependency.TargetBinding;
            HashSet<string>? nodes = null;
            if (binding == ArchitectureTopologyAssemblyEndpointBinding.Ambiguous
                && !string.IsNullOrEmpty(assembly) && _assemblyNodes.Value.TryGetValue(assembly, out var ambiguousNodes))
            {
                nodes = new HashSet<string>(ambiguousNodes, StringComparer.Ordinal);
            }

            if (Classes.TryGetValue(identity, out var selected)
                && selected.Disposition == ArchitectureTopologyEvaluator.Disposition.Mapped)
            {
                nodes ??= new HashSet<string>(StringComparer.Ordinal);
                nodes.UnionWith(selected.NodeIds);
            }

            if (nodes is not null)
            {
                nodes.IntersectWith(outgoing ? _outgoingNodes : _incomingNodes);
                entries.AddRange(nodes.Select(node => (node, dependency)));
            }
        }

        return entries.ToLookup(pair => pair.Node, pair => pair.Dependency, StringComparer.Ordinal);
    }
}
