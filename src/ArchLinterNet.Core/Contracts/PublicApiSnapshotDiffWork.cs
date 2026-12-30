namespace ArchLinterNet.Core.Contracts;

/// <summary>Optional deterministic work counts used by public API snapshot diff tests and evidence.</summary>
internal sealed class PublicApiSnapshotDiffWork
{
    internal long ActualIdentityGroupsScannedForWildcardBinding { get; set; }

    internal long ActualIdentityGroupsIndexedForWildcardBinding { get; set; }

    internal long WildcardBindingLookups { get; set; }
}
