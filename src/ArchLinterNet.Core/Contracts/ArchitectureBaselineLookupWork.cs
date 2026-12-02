namespace ArchLinterNet.Core.Contracts;

/// <summary>Optional deterministic work counts used by baseline lookup evidence and tests.</summary>
internal sealed class ArchitectureBaselineLookupWork
{
    internal long CandidateRowsScanned { get; set; }

    internal long CandidateRowsIndexed { get; set; }

    internal long CandidateLookups { get; set; }

    internal long CandidateMatchesReturned { get; set; }

    internal long NewCandidateRowsScanned { get; set; }

    internal long UnmatchedRowsScanned { get; set; }

    internal long UnmatchedRowsVisited { get; set; }

    internal long UnmatchedRowsIndexed { get; set; }

    internal long WaiverOccurrenceLookups { get; set; }

    internal long OwnerDescriptorsScanned { get; set; }

    internal long OwnerDescriptorsIndexed { get; set; }

    internal long OwnerLookups { get; set; }
}
