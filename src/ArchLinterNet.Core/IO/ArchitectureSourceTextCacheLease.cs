namespace ArchLinterNet.Core.IO;

// A one-shot hand-off of a run-scoped cache. A prepared runner can be materialized more than once
// (validation, then graph/baseline-diff); only the first materialization receives the snapshot
// produced by discovery. Any later or concurrent materialization gets a fresh cache, so no context
// can observe a cache that a previous context already disposed.
internal sealed class ArchitectureSourceTextCacheLease
{
    private ArchitectureSourceTextCache? _cache;

    internal ArchitectureSourceTextCacheLease(ArchitectureSourceTextCache cache)
    {
        _cache = cache;
    }

    internal ArchitectureSourceTextCache TakeOrCreate()
    {
        return Interlocked.Exchange(ref _cache, null) ?? new ArchitectureSourceTextCache();
    }
}
