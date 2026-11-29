using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.IO;

// One run's bounded snapshot of source text shared by project discovery, declared-type facts and
// method-body preparation. Text is keyed by canonical absolute path and validated against the
// file's last-write time on every reuse, so content changed inside a run cannot serve stale text.
// The cache retains at most a bounded number of characters and is disposed with the run; it is
// deliberately not process-global. Parse options are not part of the key because only text is
// shared; every consumer parses the same text with its own options, which keeps intentionally
// different preparations distinct.
internal sealed class ArchitectureSourceTextCache : IDisposable
{
    internal const long DefaultMaxRetainedCharacters = 32L * 1024 * 1024;

    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = new();
    private readonly Lock _gate = new();
    private readonly IArchitectureFileSystem _fileSystem;
    private readonly long _maxRetainedCharacters;
    private long _retainedCharacters;
    private bool _disposed;

    internal ArchitectureSourceTextCache(
        IArchitectureFileSystem? fileSystem = null,
        long maxRetainedCharacters = DefaultMaxRetainedCharacters)
    {
        _fileSystem = fileSystem ?? ArchitectureFileSystem.Real;
        _maxRetainedCharacters = Math.Max(0, maxRetainedCharacters);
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
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
            {
                // A changed write time invalidates the snapshot for the rest of this run.
                if (_fileSystem.GetLastWriteTimeUtc(key) == existing.Value.LastWriteTimeUtc)
                {
                    benchmarkWorkObserver?.RecordSourceTextCacheHit();
                    return existing.Value.Text;
                }

                Remove(key);
            }
        }

        benchmarkWorkObserver?.RecordSourceTextCacheMiss();
        string text = _fileSystem.ReadAllText(key);
        DateTime lastWriteTimeUtc = _fileSystem.GetLastWriteTimeUtc(key);
        onRead?.Invoke();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? raced))
            {
                return raced.Value.Text;
            }

            Retain(key, text, lastWriteTimeUtc);
            return text;
        }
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

    private void Retain(string key, string text, DateTime lastWriteTimeUtc)
    {
        // A single file larger than the whole budget is returned to its caller but never retained,
        // so one generated file cannot evict the rest of the repository or exceed the bound.
        if (text.Length > _maxRetainedCharacters) return;

        while (_retainedCharacters + text.Length > _maxRetainedCharacters && _order.First is not null)
        {
            RemoveOldest();
        }

        LinkedListNode<Entry> node = _order.AddLast(new Entry(key, text, lastWriteTimeUtc));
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

    private sealed record Entry(string Path, string Text, DateTime LastWriteTimeUtc);
}
