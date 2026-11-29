using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.IO;

// One run's bounded snapshot of source text shared by project discovery, declared-type facts and
// method-body preparation. Entries are keyed by canonical absolute path and carry the file version
// observed at read time; every reuse checks that version twice, and a snapshot that changed during
// its own read is never retained. The cache is disposed with the run and is never process-global.
// Parse options are not part of the key because only text is shared: each consumer parses the same
// text with its own options, keeping intentionally different preparations distinct.
internal sealed class ArchitectureSourceTextCache : IDisposable
{
    private const long DefaultMaxRetainedCharacters = 32L * 1024 * 1024;
    private const int DefaultMaxEntries = 8192;

    // A concurrent miss may observe a raced entry that has already gone stale; a small bounded
    // retry loop re-reads instead of serving either snapshot without a fresh version check.
    private const int ReadAttempts = 3;

    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = new();
    private readonly Lock _gate = new();
    private readonly IArchitectureFileSystem _fileSystem;
    private readonly long _maxRetainedCharacters;
    private readonly int _maxEntries;
    private long _retainedCharacters;
    private bool _disposed;

    internal ArchitectureSourceTextCache(
        IArchitectureFileSystem? fileSystem = null,
        long maxRetainedCharacters = DefaultMaxRetainedCharacters,
        int maxEntries = DefaultMaxEntries)
    {
        _fileSystem = fileSystem ?? ArchitectureFileSystem.Real;
        _maxRetainedCharacters = Math.Max(0, maxRetainedCharacters);
        _maxEntries = Math.Max(0, maxEntries);
    }

    internal IArchitectureFileSystem FileSystem => _fileSystem;

    internal long RetainedCharacters
    {
        get
        {
            lock (_gate)
            {
                return _retainedCharacters;
            }
        }
    }

    internal int RetainedEntries
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    // Raw snapshot inspection for deterministic tests; reuse always goes through GetOrRead, which
    // validates the file version before returning anything.
    internal bool TryGet(string path, out string text)
    {
        string key = NormalizePath(path);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                text = node.Value.Text;
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    // Reads through the cache's own file system so discovery, source facts and method-body
    // preparation observe the same bytes. onRead runs only when a physical read happened; a hit
    // therefore leaves consumer-specific read counters untouched.
    internal string GetOrRead(
        string path,
        BenchmarkWorkObserver? benchmarkWorkObserver = null,
        Action? onRead = null)
    {
        string key = NormalizePath(path);

        for (int attempt = 0; attempt < ReadAttempts; attempt++)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entries.TryGetValue(key, out LinkedListNode<Entry>? cached))
                {
                    string cachedText = cached.Value.Text;
                    FileVersion version = cached.Value.Version;
                    if (ReadVersion(key).Equals(version))
                    {
                        benchmarkWorkObserver?.RecordSourceTextCacheHit();
                        return cachedText;
                    }

                    Remove(key);
                }
            }

            benchmarkWorkObserver?.RecordSourceTextCacheMiss();
            FileVersion versionBefore = ReadVersion(key);
            string text = _fileSystem.ReadAllText(key);
            onRead?.Invoke();
            FileVersion versionAfter = ReadVersion(key);

            // A write that lands during ReadAllText makes the bytes and the timestamp disagree.
            // Serve the caller's text but never publish it as a reusable snapshot.
            if (versionBefore != versionAfter) continue;

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entries.TryGetValue(key, out LinkedListNode<Entry>? raced))
                {
                    if (ReadVersion(key).Equals(raced.Value.Version))
                    {
                        benchmarkWorkObserver?.RecordSourceTextCacheHit();
                        return raced.Value.Text;
                    }

                    Remove(key);
                    continue;
                }

                Retain(key, text, versionAfter);
                return text;
            }
        }

        // A continuously changing file has no stable snapshot. Fail closed instead of handing an
        // unconfirmed read to analysis; the caller's normal unreadable-input handling applies.
        throw new IOException(
            $"Source file '{key}' changed during {ReadAttempts} consecutive read attempts.");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _entries.Clear();
            _order.Clear();
            _retainedCharacters = 0;
        }
    }

    // Last-write time is the repository's existing change signal; length is included for real
    // files so a same-timestamp rewrite with a different size cannot masquerade as unchanged.
    // A same-timestamp, same-size rewrite is intentionally out of scope for the run snapshot: the
    // documented contract requires a new run after repository inputs change.
    private FileVersion ReadVersion(string key)
    {
        DateTime writeTimeUtc = _fileSystem.GetLastWriteTimeUtc(key);
        long length = ReferenceEquals(_fileSystem, ArchitectureFileSystem.Real)
            ? new FileInfo(key).Length
            : -1;
        return new FileVersion(writeTimeUtc, length);
    }

    private void Retain(string key, string text, FileVersion version)
    {
        // An oversized single file is returned but never retained, so it cannot evict the rest of
        // the repository or exceed the bound. Entries are also capped so empty files, which cost
        // no characters, still have a bounded metadata footprint.
        if (text.Length > _maxRetainedCharacters || _maxEntries == 0) return;

        while ((_retainedCharacters + text.Length > _maxRetainedCharacters
                || _entries.Count >= _maxEntries)
               && _order.First is not null)
        {
            RemoveOldest();
        }

        LinkedListNode<Entry> node = _order.AddLast(new Entry(key, text, version));
        _entries[key] = node;
        _retainedCharacters += text.Length;
    }

    private void Remove(string key)
    {
        if (_entries.Remove(key, out LinkedListNode<Entry>? node))
        {
            _order.Remove(node);
            _retainedCharacters -= node.Value.Text.Length;
        }
    }

    private void RemoveOldest()
    {
        LinkedListNode<Entry>? oldest = _order.First;
        if (oldest is null) return;

        _order.RemoveFirst();
        _entries.Remove(oldest.Value.Path);
        _retainedCharacters -= oldest.Value.Text.Length;
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path);
    }

    private sealed record Entry(string Path, string Text, FileVersion Version);

    private readonly record struct FileVersion(DateTime WriteTimeUtc, long Length);
}
