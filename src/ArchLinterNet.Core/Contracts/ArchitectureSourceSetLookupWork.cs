namespace ArchLinterNet.Core.Contracts;

/// <summary>Optional deterministic work counts used by source-set lookup evidence and tests.</summary>
internal sealed class ArchitectureSourceSetLookupWork
{
    internal long NamespaceGlobParses { get; set; }

    internal long NamespaceGlobCandidateChecks { get; set; }

    internal long ExplicitMemberMembershipQueries { get; set; }

    internal long ExplicitMemberMembershipProbes { get; set; }

    internal long ExplicitMemberUniverseEntriesScanned { get; set; }

    internal long ExplicitMemberUniverseEntriesIndexed { get; set; }

    internal long LayerUniverseMaterializations { get; set; }

    internal long LayerUniverseEntriesMaterialized { get; set; }
}
