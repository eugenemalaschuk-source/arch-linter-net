using System.Diagnostics;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.Execution;

internal sealed class ArchitectureSourcePathOwnershipIndex
{
    private static readonly StringComparer _ordinal = StringComparer.Ordinal;

    private readonly Dictionary<string, OwnershipBucket> _ownersByPath = new(_ordinal);
    private readonly BenchmarkWorkObserver? _benchmarkWorkObserver;

    internal ArchitectureSourcePathOwnershipIndex(
        IReadOnlyList<(string SourcePath, string AssemblyName)> ownershipEntries,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        ArgumentNullException.ThrowIfNull(ownershipEntries);
        _benchmarkWorkObserver = benchmarkWorkObserver;
        long startTimestamp = benchmarkWorkObserver is null ? 0 : Stopwatch.GetTimestamp();
        long allocatedBytesBefore = benchmarkWorkObserver is null ? 0 : GC.GetAllocatedBytesForCurrentThread();

        try
        {
            foreach ((string sourcePath, string assemblyName) in ownershipEntries)
            {
                // BuildSourcePathAssemblyOwnership owns the sole normalization boundary. Keeping
                // the already-normalized key verbatim is important for parity with the baseline
                // resolver (including significant trailing spaces in a normalized path).
                if (!_ownersByPath.TryGetValue(sourcePath, out OwnershipBucket? owners))
                {
                    owners = new OwnershipBucket();
                    _ownersByPath.Add(sourcePath, owners);
                }

                owners.Add(assemblyName);
                benchmarkWorkObserver?.RecordSourceOwnershipIndexEntry();
            }
        }
        finally
        {
            if (benchmarkWorkObserver is not null)
            {
                benchmarkWorkObserver.RecordSourceOwnershipIndexPreparation(
                    Stopwatch.GetElapsedTime(startTimestamp).Ticks,
                    GC.GetAllocatedBytesForCurrentThread() - allocatedBytesBefore);
            }
        }
    }

    internal string? Resolve(string normalizedFilePath, Dictionary<string, string?> directoryOwnershipCache)
    {
        ArgumentNullException.ThrowIfNull(normalizedFilePath);
        ArgumentNullException.ThrowIfNull(directoryOwnershipCache);
        if (_benchmarkWorkObserver is null)
        {
            return ResolveCore(normalizedFilePath, directoryOwnershipCache);
        }

        long startTimestamp = Stopwatch.GetTimestamp();
        long allocatedBytesBefore = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            return ResolveCore(normalizedFilePath, directoryOwnershipCache);
        }
        finally
        {
            _benchmarkWorkObserver.RecordSourceOwnershipResolution(
                Stopwatch.GetElapsedTime(startTimestamp).Ticks,
                GC.GetAllocatedBytesForCurrentThread() - allocatedBytesBefore);
        }
    }

    private string? ResolveCore(string normalizedFilePath, Dictionary<string, string?> directoryOwnershipCache)
    {
        _benchmarkWorkObserver?.RecordSourceOwnershipExactPathProbe();
        if (_ownersByPath.TryGetValue(normalizedFilePath, out OwnershipBucket? exactOwners))
        {
            return exactOwners.EntryCount == 1 ? exactOwners.SingleOwner : null;
        }

        string directoryPath = GetDirectoryPath(normalizedFilePath);
        if (directoryOwnershipCache.TryGetValue(directoryPath, out string? cachedOwner))
        {
            _benchmarkWorkObserver?.RecordSourceOwnershipDirectoryCacheHit();
            return cachedOwner;
        }

        _benchmarkWorkObserver?.RecordSourceOwnershipDirectoryCacheMiss();
        string? owner = ResolveLongestAncestor(directoryPath);
        // Keep query-path memoization bounded by the owner index size. The index must remain
        // O(P) even when a solution has a distinct directory for every source file.
        if (directoryOwnershipCache.Count < _ownersByPath.Count)
        {
            directoryOwnershipCache.Add(directoryPath, owner);
            _benchmarkWorkObserver?.RecordSourceOwnershipDirectoryCacheStore();
        }

        return owner;
    }

    private string? ResolveLongestAncestor(string directoryPath)
    {
        string ancestorPath = directoryPath;
        int longestLength = -1;
        string? singleOwner = null;
        bool isAmbiguous = false;
        while (true)
        {
            _benchmarkWorkObserver?.RecordSourceOwnershipAncestorPathProbe();
            if (_ownersByPath.TryGetValue(ancestorPath, out OwnershipBucket? ancestorOwners))
            {
                int pathLength = ancestorPath.Length;
                if (pathLength > longestLength)
                {
                    longestLength = pathLength;
                    singleOwner = null;
                    isAmbiguous = false;
                }

                if (pathLength == longestLength)
                {
                    if (!ancestorOwners.TryGetSingleOwner(out string? ancestorOwner))
                    {
                        return null;
                    }
                    else if (singleOwner is null)
                    {
                        singleOwner = ancestorOwner;
                    }
                    else if (!_ordinal.Equals(singleOwner, ancestorOwner))
                    {
                        isAmbiguous = true;
                    }
                }
            }

            if (ancestorPath == ".")
            {
                return isAmbiguous ? null : singleOwner;
            }

            int slash = ancestorPath.LastIndexOf('/');
            string nextAncestorPath = slash > 0 ? ancestorPath[..slash] : ".";
            if (longestLength > nextAncestorPath.Length)
            {
                return isAmbiguous ? null : singleOwner;
            }

            ancestorPath = nextAncestorPath;
        }
    }

    private sealed class OwnershipBucket
    {
        private string? _singleOwner;

        internal int EntryCount { get; private set; }
        private bool IsAmbiguous { get; set; }
        internal string? SingleOwner => _singleOwner;

        internal bool TryGetSingleOwner(out string? owner)
        {
            owner = IsAmbiguous ? null : _singleOwner;
            return !IsAmbiguous;
        }

        internal void Add(string assemblyName)
        {
            if (EntryCount == 0)
            {
                _singleOwner = assemblyName;
            }
            else if (!_ordinal.Equals(_singleOwner, assemblyName))
            {
                IsAmbiguous = true;
            }

            EntryCount++;
        }
    }

    private static string GetDirectoryPath(string filePath)
    {
        int slash = filePath.LastIndexOf('/');
        return slash > 0 ? filePath[..slash] : ".";
    }

}
