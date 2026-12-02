using ArchLinterNet.Core.Model;

namespace ArchLinterNet.Core.Contracts;

/// <summary>Operation-local candidate buckets for comparison or migration lookups.</summary>
internal sealed class ArchitectureBaselineCandidateIndex
{
    private readonly Dictionary<string, List<ArchitectureBaselineCandidate>> _byGroup = new(StringComparer.Ordinal);
    private readonly Dictionary<LegacyKey, List<ArchitectureBaselineCandidate>>? _legacy;
    private readonly Dictionary<StructuredKey, List<ArchitectureBaselineCandidate>>? _structured;

    internal ArchitectureBaselineCandidateIndex(
        IReadOnlyList<ArchitectureBaselineCandidate> candidates,
        bool useStructuredIdentity,
        ArchitectureBaselineLookupWork? work)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (useStructuredIdentity)
        {
            _structured = new Dictionary<StructuredKey, List<ArchitectureBaselineCandidate>>(StructuredKeyComparer.Instance);
        }
        else
        {
            _legacy = new Dictionary<LegacyKey, List<ArchitectureBaselineCandidate>>(LegacyKeyComparer.Instance);
        }

        foreach (ArchitectureBaselineCandidate candidate in candidates)
        {
            if (work is not null)
            {
                work.CandidateRowsIndexed++;
            }

            if (!_byGroup.TryGetValue(candidate.ContractGroup, out List<ArchitectureBaselineCandidate>? groupCandidates))
            {
                groupCandidates = [];
                _byGroup.Add(candidate.ContractGroup, groupCandidates);
            }

            groupCandidates.Add(candidate);
            if (candidate.ContractId is not { } contractId)
            {
                continue;
            }

            if (_legacy is not null)
            {
                Add(_legacy, new LegacyKey(
                    candidate.ContractGroup,
                    contractId,
                    candidate.SourceType,
                    candidate.ForbiddenReference), candidate);
                continue;
            }

            ArchitectureViolationIdentity identity = candidate.Identity
                ?? ArchitectureBaselineComparer.BuildFallbackIdentity(candidate.ContractGroup, contractId, candidate);
            if (identity.ContractId is not { } identityContractId)
            {
                continue;
            }

            Add(_structured!, new StructuredKey(
                candidate.ContractGroup,
                identityContractId,
                identity with { ContractId = string.Empty }), candidate);
        }
    }

    internal IReadOnlyList<ArchitectureBaselineCandidate> CandidatesForGroup(string groupName)
    {
        return _byGroup.TryGetValue(groupName, out List<ArchitectureBaselineCandidate>? candidates)
            ? candidates
            : Array.Empty<ArchitectureBaselineCandidate>();
    }

    internal IReadOnlyList<ArchitectureBaselineCandidate> FindLegacy(
        string groupName,
        string contractId,
        string sourceType,
        string forbiddenReference)
    {
        if (_legacy is null)
        {
            throw new InvalidOperationException("The candidate index was not built for legacy matching.");
        }

        return _legacy.TryGetValue(
            new LegacyKey(groupName, contractId, sourceType, forbiddenReference),
            out List<ArchitectureBaselineCandidate>? candidates)
            ? candidates
            : Array.Empty<ArchitectureBaselineCandidate>();
    }

    internal IReadOnlyList<ArchitectureBaselineCandidate> FindStructured(
        string groupName,
        ArchitectureViolationIdentity identity)
    {
        if (_structured is null)
        {
            throw new InvalidOperationException("The candidate index was not built for structured matching.");
        }

        return _structured.TryGetValue(
            new StructuredKey(groupName, identity.ContractId, identity with { ContractId = string.Empty }),
            out List<ArchitectureBaselineCandidate>? candidates)
            ? candidates
            : Array.Empty<ArchitectureBaselineCandidate>();
    }

    private static void Add<TKey>(
        Dictionary<TKey, List<ArchitectureBaselineCandidate>> index,
        TKey key,
        ArchitectureBaselineCandidate candidate)
        where TKey : notnull
    {
        if (!index.TryGetValue(key, out List<ArchitectureBaselineCandidate>? candidates))
        {
            candidates = [];
            index.Add(key, candidates);
        }

        candidates.Add(candidate);
    }

    private readonly record struct LegacyKey(
        string GroupName,
        string ContractId,
        string SourceType,
        string ForbiddenReference);

    private readonly record struct StructuredKey(
        string GroupName,
        string ContractId,
        ArchitectureViolationIdentity Identity);

    private sealed class LegacyKeyComparer : IEqualityComparer<LegacyKey>
    {
        internal static LegacyKeyComparer Instance { get; } = new();

        public bool Equals(LegacyKey left, LegacyKey right)
        {
            return string.Equals(left.GroupName, right.GroupName, StringComparison.Ordinal)
                && string.Equals(left.ContractId, right.ContractId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.SourceType, right.SourceType, StringComparison.Ordinal)
                && string.Equals(left.ForbiddenReference, right.ForbiddenReference, StringComparison.Ordinal);
        }

        public int GetHashCode(LegacyKey key)
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(key.GroupName),
                StringComparer.OrdinalIgnoreCase.GetHashCode(key.ContractId),
                StringComparer.Ordinal.GetHashCode(key.SourceType),
                StringComparer.Ordinal.GetHashCode(key.ForbiddenReference));
        }
    }

    private sealed class StructuredKeyComparer : IEqualityComparer<StructuredKey>
    {
        internal static StructuredKeyComparer Instance { get; } = new();

        public bool Equals(StructuredKey left, StructuredKey right)
        {
            return string.Equals(left.GroupName, right.GroupName, StringComparison.Ordinal)
                && string.Equals(left.ContractId, right.ContractId, StringComparison.OrdinalIgnoreCase)
                && left.Identity == right.Identity;
        }

        public int GetHashCode(StructuredKey key)
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(key.GroupName),
                StringComparer.OrdinalIgnoreCase.GetHashCode(key.ContractId),
                key.Identity);
        }
    }
}
