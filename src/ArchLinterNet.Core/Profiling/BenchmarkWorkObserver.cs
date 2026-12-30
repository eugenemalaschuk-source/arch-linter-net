using System.Collections.ObjectModel;

namespace ArchLinterNet.Core.Profiling;

/// <summary>
///     Optional, per-invocation observations for a small fixed set of Core work boundaries used by
///     benchmark evidence. Callers own the instance and pass it explicitly; it has no ambient state.
/// </summary>
internal sealed class BenchmarkWorkObserver
{
    private long _astSemanticLookups;
    private long _celContextConstructions;
    private long _coChangeClusterBuildElapsedTicks;
    private long _coChangeClusterEdgeVisits;
    private long _contractMetadataIndexPathScans;
    private long _contractMetadataNodeVisits;
    private long _contractMetadataOwnerBucketLookups;
    private long _friendAssemblySourceDirectoriesEnumerated;
    private long _friendAssemblySourceFilesEnumerated;
    private long _friendAssemblySourceFileParses;
    private long _friendAssemblySourceFileReads;
    private long _friendAssemblySourceVerificationReads;
    private long _layerMembershipProbes;
    private long _methodBodyBuildContextResolutions;
    private long _methodBodyCompilationCalls;
    private long _methodBodyIlMethodVisits;
    private long _methodBodyIlTypeVisits;
    private long _methodBodyOwnershipComparisons;
    private long _methodBodyOwnershipProjectDirectories;
    private long _methodBodyOwnershipLookups;
    private long _methodBodySourceDirectoriesEnumerated;
    private long _methodBodySourceFilesEnumerated;
    private long _methodBodySourceFileReads;
    private long _methodBodySyntaxTreeParseCalls;
    private long _methodBodySyntaxTrees;
    private long _projectFileParses;
    private long _sourceFactFileParses;
    private long _sourceFactSourceFileReads;
    private long _sourceOwnershipAncestorPathProbes;
    private long _sourceOwnershipDirectoryCacheHits;
    private long _sourceOwnershipDirectoryCacheMisses;
    private long _sourceOwnershipDirectoryCacheStores;
    private long _sourceOwnershipExactPathProbes;
    private long _sourceOwnershipIndexEntries;
    private long _sourceOwnershipIndexPreparationAllocatedBytes;
    private long _sourceOwnershipIndexPreparationElapsedTicks;
    private long _sourceOwnershipResolutionElapsedTicks;
    private long _sourceOwnershipResolverAllocatedBytes;
    private long _sourceOwnershipResolverLookups;
    private long _sourceTextCacheHits;
    private long _sourceTextCacheMisses;

    internal long ProjectFileParses => Interlocked.Read(ref _projectFileParses);
    internal long SourceFactFileParses => Interlocked.Read(ref _sourceFactFileParses);
    internal long SourceFactSourceFileReads => Interlocked.Read(ref _sourceFactSourceFileReads);
    internal long SourceOwnershipAncestorPathProbes => Interlocked.Read(ref _sourceOwnershipAncestorPathProbes);
    internal long SourceOwnershipDirectoryCacheHits => Interlocked.Read(ref _sourceOwnershipDirectoryCacheHits);
    internal long SourceOwnershipDirectoryCacheMisses => Interlocked.Read(ref _sourceOwnershipDirectoryCacheMisses);
    internal long SourceOwnershipDirectoryCacheStores => Interlocked.Read(ref _sourceOwnershipDirectoryCacheStores);
    internal long SourceOwnershipExactPathProbes => Interlocked.Read(ref _sourceOwnershipExactPathProbes);
    internal long SourceOwnershipIndexEntries => Interlocked.Read(ref _sourceOwnershipIndexEntries);
    internal long SourceOwnershipIndexPreparationAllocatedBytes =>
        Interlocked.Read(ref _sourceOwnershipIndexPreparationAllocatedBytes);
    internal long SourceOwnershipIndexPreparationElapsedTicks =>
        Interlocked.Read(ref _sourceOwnershipIndexPreparationElapsedTicks);
    internal long SourceOwnershipResolutionElapsedTicks =>
        Interlocked.Read(ref _sourceOwnershipResolutionElapsedTicks);
    internal long SourceOwnershipResolverAllocatedBytes =>
        Interlocked.Read(ref _sourceOwnershipResolverAllocatedBytes);
    internal long SourceOwnershipResolverLookups => Interlocked.Read(ref _sourceOwnershipResolverLookups);
    internal long SourceTextCacheHits => Interlocked.Read(ref _sourceTextCacheHits);
    internal long SourceTextCacheMisses => Interlocked.Read(ref _sourceTextCacheMisses);
    internal long FriendAssemblySourceDirectoriesEnumerated =>
        Interlocked.Read(ref _friendAssemblySourceDirectoriesEnumerated);
    internal long FriendAssemblySourceFilesEnumerated =>
        Interlocked.Read(ref _friendAssemblySourceFilesEnumerated);
    internal long FriendAssemblySourceFileReads => Interlocked.Read(ref _friendAssemblySourceFileReads);
    internal long FriendAssemblySourceVerificationReads =>
        Interlocked.Read(ref _friendAssemblySourceVerificationReads);
    internal long FriendAssemblySourceFileParses => Interlocked.Read(ref _friendAssemblySourceFileParses);
    internal long MethodBodyCompilationCalls => Interlocked.Read(ref _methodBodyCompilationCalls);
    internal long MethodBodySyntaxTrees => Interlocked.Read(ref _methodBodySyntaxTrees);
    internal long MethodBodySyntaxTreeParseCalls => Interlocked.Read(ref _methodBodySyntaxTreeParseCalls);
    internal long MethodBodySourceDirectoriesEnumerated => Interlocked.Read(ref _methodBodySourceDirectoriesEnumerated);
    internal long MethodBodySourceFilesEnumerated => Interlocked.Read(ref _methodBodySourceFilesEnumerated);
    internal long MethodBodySourceFileReads => Interlocked.Read(ref _methodBodySourceFileReads);
    internal long MethodBodyOwnershipLookups => Interlocked.Read(ref _methodBodyOwnershipLookups);
    internal long MethodBodyOwnershipProjectDirectories => Interlocked.Read(ref _methodBodyOwnershipProjectDirectories);
    internal long MethodBodyOwnershipComparisons => Interlocked.Read(ref _methodBodyOwnershipComparisons);
    internal long MethodBodyBuildContextResolutions => Interlocked.Read(ref _methodBodyBuildContextResolutions);
    internal long MethodBodyIlTypeVisits => Interlocked.Read(ref _methodBodyIlTypeVisits);
    internal long MethodBodyIlMethodVisits => Interlocked.Read(ref _methodBodyIlMethodVisits);
    internal long AstSemanticLookups => Interlocked.Read(ref _astSemanticLookups);
    internal long LayerMembershipProbes => Interlocked.Read(ref _layerMembershipProbes);
    internal long CelContextConstructions => Interlocked.Read(ref _celContextConstructions);
    internal long CoChangeClusterBuildElapsedTicks => Interlocked.Read(ref _coChangeClusterBuildElapsedTicks);
    internal long CoChangeClusterEdgeVisits => Interlocked.Read(ref _coChangeClusterEdgeVisits);
    internal long ContractMetadataIndexPathScans => Interlocked.Read(ref _contractMetadataIndexPathScans);
    internal long ContractMetadataNodeVisits => Interlocked.Read(ref _contractMetadataNodeVisits);
    internal long ContractMetadataOwnerBucketLookups => Interlocked.Read(ref _contractMetadataOwnerBucketLookups);

    internal void RecordProjectFileParse()
    {
        Interlocked.Increment(ref _projectFileParses);
    }

    internal void RecordSourceFactFileParse()
    {
        Interlocked.Increment(ref _sourceFactFileParses);
    }

    internal void RecordSourceFactSourceFileRead()
    {
        Interlocked.Increment(ref _sourceFactSourceFileReads);
    }

    internal void RecordSourceOwnershipResolution(long elapsedTicks, long allocatedBytes)
    {
        Interlocked.Increment(ref _sourceOwnershipResolverLookups);
        Interlocked.Add(ref _sourceOwnershipResolutionElapsedTicks, elapsedTicks);
        Interlocked.Add(ref _sourceOwnershipResolverAllocatedBytes, allocatedBytes);
    }

    internal void RecordSourceOwnershipIndexEntry()
    {
        Interlocked.Increment(ref _sourceOwnershipIndexEntries);
    }

    internal void RecordSourceOwnershipIndexPreparation(long elapsedTicks, long allocatedBytes)
    {
        Interlocked.Add(ref _sourceOwnershipIndexPreparationElapsedTicks, elapsedTicks);
        Interlocked.Add(ref _sourceOwnershipIndexPreparationAllocatedBytes, allocatedBytes);
    }

    internal void RecordSourceOwnershipExactPathProbe()
    {
        Interlocked.Increment(ref _sourceOwnershipExactPathProbes);
    }

    internal void RecordSourceOwnershipAncestorPathProbe()
    {
        Interlocked.Increment(ref _sourceOwnershipAncestorPathProbes);
    }

    internal void RecordSourceOwnershipDirectoryCacheHit()
    {
        Interlocked.Increment(ref _sourceOwnershipDirectoryCacheHits);
    }

    internal void RecordSourceOwnershipDirectoryCacheMiss()
    {
        Interlocked.Increment(ref _sourceOwnershipDirectoryCacheMisses);
    }

    internal void RecordSourceOwnershipDirectoryCacheStore()
    {
        Interlocked.Increment(ref _sourceOwnershipDirectoryCacheStores);
    }

    internal void RecordSourceTextCacheHit()
    {
        Interlocked.Increment(ref _sourceTextCacheHits);
    }

    internal void RecordSourceTextCacheMiss()
    {
        Interlocked.Increment(ref _sourceTextCacheMisses);
    }

    internal void RecordFriendAssemblySourceDirectoryEnumerated()
    {
        Interlocked.Increment(ref _friendAssemblySourceDirectoriesEnumerated);
    }

    internal void RecordFriendAssemblySourceFileEnumerated()
    {
        Interlocked.Increment(ref _friendAssemblySourceFilesEnumerated);
    }

    internal void RecordFriendAssemblySourceFileRead()
    {
        Interlocked.Increment(ref _friendAssemblySourceFileReads);
    }

    internal void RecordFriendAssemblySourceVerificationRead()
    {
        Interlocked.Increment(ref _friendAssemblySourceVerificationReads);
    }

    internal void RecordFriendAssemblySourceFileParse()
    {
        Interlocked.Increment(ref _friendAssemblySourceFileParses);
    }

    internal void RecordMethodBodyCompilation(long syntaxTreeCount)
    {
        Interlocked.Increment(ref _methodBodyCompilationCalls);
        Interlocked.Add(ref _methodBodySyntaxTrees, syntaxTreeCount);
    }

    internal void RecordMethodBodySyntaxTreeParse()
    {
        Interlocked.Increment(ref _methodBodySyntaxTreeParseCalls);
    }

    internal void RecordMethodBodySourceDirectoryEnumerated()
    {
        Interlocked.Increment(ref _methodBodySourceDirectoriesEnumerated);
    }

    internal void RecordMethodBodySourceFileEnumerated()
    {
        Interlocked.Increment(ref _methodBodySourceFilesEnumerated);
    }

    internal void RecordMethodBodySourceFileRead()
    {
        Interlocked.Increment(ref _methodBodySourceFileReads);
    }

    internal void RecordMethodBodyOwnershipLookup()
    {
        Interlocked.Increment(ref _methodBodyOwnershipLookups);
    }

    internal void RecordMethodBodyOwnershipProjectDirectory()
    {
        Interlocked.Increment(ref _methodBodyOwnershipProjectDirectories);
    }

    internal void RecordMethodBodyOwnershipComparison()
    {
        Interlocked.Increment(ref _methodBodyOwnershipComparisons);
    }

    internal void RecordMethodBodyBuildContextResolution()
    {
        Interlocked.Increment(ref _methodBodyBuildContextResolutions);
    }

    internal void RecordMethodBodyIlTypeVisit()
    {
        Interlocked.Increment(ref _methodBodyIlTypeVisits);
    }

    internal void RecordMethodBodyIlMethodVisit()
    {
        Interlocked.Increment(ref _methodBodyIlMethodVisits);
    }

    internal void RecordAstSemanticLookup()
    {
        Interlocked.Increment(ref _astSemanticLookups);
    }

    internal void RecordLayerMembershipProbe()
    {
        Interlocked.Increment(ref _layerMembershipProbes);
    }

    internal void RecordCelContextConstruction()
    {
        Interlocked.Increment(ref _celContextConstructions);
    }

    internal void RecordCoChangeClusterBuild(long elapsedTicks, long edgeVisits)
    {
        Interlocked.Add(ref _coChangeClusterBuildElapsedTicks, elapsedTicks);
        Interlocked.Add(ref _coChangeClusterEdgeVisits, edgeVisits);
    }

    internal void RecordContractMetadataIndexPathScan()
    {
        Interlocked.Increment(ref _contractMetadataIndexPathScans);
    }

    internal void RecordContractMetadataNodeVisit()
    {
        Interlocked.Increment(ref _contractMetadataNodeVisits);
    }

    internal void RecordContractMetadataOwnerBucketLookup()
    {
        Interlocked.Increment(ref _contractMetadataOwnerBucketLookups);
    }

    /// <summary>
    ///     Returns only boundaries observed at least once. A missing key therefore means that the
    ///     invocation did not exercise that boundary, while the properties above retain exact zero
    ///     values for focused assertions.
    /// </summary>
    internal IReadOnlyDictionary<string, long> Snapshot()
    {
        Dictionary<string, long> values = new(StringComparer.Ordinal);
        AddIfObserved(values, nameof(ProjectFileParses), ProjectFileParses);
        AddIfObserved(values, nameof(SourceFactFileParses), SourceFactFileParses);
        AddIfObserved(values, nameof(SourceFactSourceFileReads), SourceFactSourceFileReads);
        AddIfObserved(values, nameof(SourceOwnershipAncestorPathProbes), SourceOwnershipAncestorPathProbes);
        AddIfObserved(values, nameof(SourceOwnershipDirectoryCacheHits), SourceOwnershipDirectoryCacheHits);
        AddIfObserved(values, nameof(SourceOwnershipDirectoryCacheMisses), SourceOwnershipDirectoryCacheMisses);
        AddIfObserved(values, nameof(SourceOwnershipDirectoryCacheStores), SourceOwnershipDirectoryCacheStores);
        AddIfObserved(values, nameof(SourceOwnershipExactPathProbes), SourceOwnershipExactPathProbes);
        AddIfObserved(values, nameof(SourceOwnershipIndexEntries), SourceOwnershipIndexEntries);
        AddIfObserved(values, nameof(SourceOwnershipIndexPreparationAllocatedBytes),
            SourceOwnershipIndexPreparationAllocatedBytes);
        AddIfObserved(values, nameof(SourceOwnershipIndexPreparationElapsedTicks),
            SourceOwnershipIndexPreparationElapsedTicks);
        AddIfObserved(values, nameof(SourceOwnershipResolutionElapsedTicks), SourceOwnershipResolutionElapsedTicks);
        AddIfObserved(values, nameof(SourceOwnershipResolverAllocatedBytes), SourceOwnershipResolverAllocatedBytes);
        AddIfObserved(values, nameof(SourceOwnershipResolverLookups), SourceOwnershipResolverLookups);
        AddIfObserved(values, nameof(SourceTextCacheHits), SourceTextCacheHits);
        AddIfObserved(values, nameof(SourceTextCacheMisses), SourceTextCacheMisses);
        AddIfObserved(values, nameof(FriendAssemblySourceDirectoriesEnumerated),
            FriendAssemblySourceDirectoriesEnumerated);
        AddIfObserved(values, nameof(FriendAssemblySourceFilesEnumerated), FriendAssemblySourceFilesEnumerated);
        AddIfObserved(values, nameof(FriendAssemblySourceFileReads), FriendAssemblySourceFileReads);
        AddIfObserved(values, nameof(FriendAssemblySourceVerificationReads), FriendAssemblySourceVerificationReads);
        AddIfObserved(values, nameof(FriendAssemblySourceFileParses), FriendAssemblySourceFileParses);
        AddIfObserved(values, nameof(MethodBodyCompilationCalls), MethodBodyCompilationCalls);
        AddIfObserved(values, nameof(MethodBodySyntaxTrees), MethodBodySyntaxTrees);
        AddIfObserved(values, nameof(MethodBodySyntaxTreeParseCalls), MethodBodySyntaxTreeParseCalls);
        AddIfObserved(values, nameof(MethodBodySourceDirectoriesEnumerated), MethodBodySourceDirectoriesEnumerated);
        AddIfObserved(values, nameof(MethodBodySourceFilesEnumerated), MethodBodySourceFilesEnumerated);
        AddIfObserved(values, nameof(MethodBodySourceFileReads), MethodBodySourceFileReads);
        AddIfObserved(values, nameof(MethodBodyOwnershipLookups), MethodBodyOwnershipLookups);
        AddIfObserved(values, nameof(MethodBodyOwnershipProjectDirectories), MethodBodyOwnershipProjectDirectories);
        AddIfObserved(values, nameof(MethodBodyOwnershipComparisons), MethodBodyOwnershipComparisons);
        AddIfObserved(values, nameof(MethodBodyBuildContextResolutions), MethodBodyBuildContextResolutions);
        AddIfObserved(values, nameof(MethodBodyIlTypeVisits), MethodBodyIlTypeVisits);
        AddIfObserved(values, nameof(MethodBodyIlMethodVisits), MethodBodyIlMethodVisits);
        AddIfObserved(values, nameof(AstSemanticLookups), AstSemanticLookups);
        AddIfObserved(values, nameof(LayerMembershipProbes), LayerMembershipProbes);
        AddIfObserved(values, nameof(CelContextConstructions), CelContextConstructions);
        AddIfObserved(values, nameof(CoChangeClusterBuildElapsedTicks), CoChangeClusterBuildElapsedTicks);
        AddIfObserved(values, nameof(CoChangeClusterEdgeVisits), CoChangeClusterEdgeVisits);
        AddIfObserved(values, nameof(ContractMetadataIndexPathScans), ContractMetadataIndexPathScans);
        AddIfObserved(values, nameof(ContractMetadataNodeVisits), ContractMetadataNodeVisits);
        AddIfObserved(values, nameof(ContractMetadataOwnerBucketLookups), ContractMetadataOwnerBucketLookups);
        return new ReadOnlyDictionary<string, long>(values);
    }

    private static void AddIfObserved(Dictionary<string, long> values, string name, long value)
    {
        if (value > 0) values.Add(name, value);
    }
}
