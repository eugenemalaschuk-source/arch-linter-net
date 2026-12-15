using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Scanning;

namespace ArchLinterNet.Core.Execution;

internal static class ArchitectureExternalDependencyMetricCalculator
{
    internal static ArchitectureMetricRawEvidence ExternalGroups(
        ArchitectureAnalysisSession session,
        ArchitectureTopologyEvaluator.Projection topology,
        string node,
        IReadOnlyList<ArchitectureExternalDependencyFact> facts,
        IReadOnlySet<Type>? incompleteSourceTypes = null,
        Prepared? prepared = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(facts);
        return (prepared ?? new Prepared(session, topology, facts, incompleteSourceTypes)).Calculate(node);
    }

    // Bind each source type once. Retain facts and their actual mapped memberships, without
    // expanding combinations of groups or metric definitions.
    internal sealed class Prepared
    {
        private readonly ArchitectureAnalysisSession _session;
        private readonly ArchitectureTopologyEvaluator.Projection _topology;
        private readonly ILookup<string, (ArchitectureExternalDependencyFact Fact,
            ArchitectureTopologyEvaluator.SubjectClassification Source)> _factsByNode;
        private readonly HashSet<string> _incompleteNodes = new(StringComparer.Ordinal);

        internal Prepared(
            ArchitectureAnalysisSession session,
            ArchitectureTopologyEvaluator.Projection topology,
            IReadOnlyList<ArchitectureExternalDependencyFact> facts,
            IReadOnlySet<Type>? incompleteSourceTypes,
            ArchitectureMetricFactIndex? index = null,
            IReadOnlySet<string>? requestedNodes = null)
        {
            _session = session;
            _topology = topology;
            index ??= new ArchitectureMetricFactIndex(topology, []);
            Dictionary<Type, ArchitectureTopologyEvaluator.SubjectClassification[]> sources = new();
            ArchitectureTopologyEvaluator.SubjectClassification[] Find(Type type)
            {
                if (!sources.TryGetValue(type, out var matches))
                {
                    string identity = ResolveMetricSubjectIdentity(topology, type, session);
                    matches = index.ForIdentity(identity)
                        .Where(c => c.Disposition == ArchitectureTopologyEvaluator.Disposition.Mapped).ToArray();
                    sources.Add(type, matches);
                }

                return matches;
            }

            if (incompleteSourceTypes is not null)
            {
                foreach (Type type in incompleteSourceTypes)
                    foreach (var source in Find(type))
                        _incompleteNodes.UnionWith(source.NodeIds);
            }

            var entries = new List<(string Node, ArchitectureExternalDependencyFact Fact,
                ArchitectureTopologyEvaluator.SubjectClassification Source)>();
            foreach (ArchitectureExternalDependencyFact fact in facts)
                foreach (var source in Find(fact.SourceType))
                    foreach (string node in source.NodeIds.Distinct(StringComparer.Ordinal))
                    {
                        if (requestedNodes is null || requestedNodes.Contains(node))
                            entries.Add((node, fact, source));
                    }

            _factsByNode = entries.ToLookup(e => e.Node, e => (e.Fact, e.Source), StringComparer.Ordinal);
        }

        internal ArchitectureMetricRawEvidence Calculate(string node)
        {
            if (_incompleteNodes.Contains(node))
                return new(node, null, [ArchitectureApplicabilityReasonCodes.MissingRequiredInput], Array.Empty<string>());

            List<string> reasons = new();
            List<string> contributors = new();
            foreach (var (fact, source) in _factsByNode[node])
            {
                if (_topology.Topology.SubjectKind == "project"
                    && !ArchitectureTopologyMetricCalculator.HasCanonicalProjectOwner(_session, source.Subject))
                    reasons.Add(ArchitectureApplicabilityReasonCodes.MissingRequiredInput);
                else
                    contributors.Add(fact.GroupName);
            }

            return new(node, null, reasons, contributors);
        }
    }

    private static string ResolveMetricSubjectIdentity(
        ArchitectureTopologyEvaluator.Projection topology,
        Type sourceType,
        ArchitectureAnalysisSession session)
    {
        string fullTypeName = ArchitectureTypeNames.SafeFullName(sourceType);
        string project = ArchitectureTopologyMetricObserver.ResolveProjectForMetric(session, sourceType);
        string assembly = ArchitectureTypeNames.SafeAssemblyName(sourceType) ?? string.Empty;
        string canonicalAssemblyIdentity = ArchitectureTopologyMetricObserver.ResolveCanonicalAssemblyIdentity(sourceType);
        string subject = topology.Topology.SubjectKind switch
        {
            "type" => fullTypeName,
            "namespace" => ArchitectureTypeNames.SafeNamespace(sourceType),
            "project" => project,
            "assembly" => assembly,
            _ => string.Empty,
        };
        return ArchitectureTopologyMetricObserver.BuildMetricSubjectIdentity(
            topology.Topology.SubjectKind, project, assembly, canonicalAssemblyIdentity, subject);
    }
}
