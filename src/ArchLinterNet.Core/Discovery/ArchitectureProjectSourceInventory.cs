using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.Discovery;

// Per-discovery cache keyed by project directory. Shared roots (for example Unity-generated
// project files that all live at the repository root) enumerate, read and parse each source file
// once, and the stale-output check reuses the same inventory. Before each project starts, the
// directory is re-enumerated and re-stat'ed; a changed file set or write time rebuilds the inventory
// instead of serving stale friend facts or stale staleness evidence. The cache owns no process-wide
// state and is disposed when discovery finishes.
internal sealed class ArchitectureProjectSourceInventory : IDisposable
{
    // Path identity must follow the host file system. On case-sensitive systems Domain and domain
    // are different directories; merging them would mix friend facts and write times.
    private const int FingerprintAttempts = 3;

    private static readonly StringComparer _directoryComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IArchitectureFileSystem _fileSystem;
    private readonly ArchitectureSourceTextCache? _sourceTextCache;
    private readonly BenchmarkWorkObserver? _benchmarkWorkObserver;
    private readonly Dictionary<string, DirectoryInventory> _directories = new(_directoryComparer);
    private readonly Lock _gate = new();
    private bool _disposed;

    internal ArchitectureProjectSourceInventory(
        IArchitectureFileSystem fileSystem,
        ArchitectureSourceTextCache? sourceTextCache,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        _fileSystem = fileSystem;
        _sourceTextCache = sourceTextCache;
        _benchmarkWorkObserver = benchmarkWorkObserver;
    }

    internal ArchitectureProjectSourceSnapshot BeginProject(string projectDirectory)
    {
        string key = Path.GetFullPath(projectDirectory);
        for (int attempt = 0; attempt < FingerprintAttempts; attempt++)
        {
            DirectoryFingerprint before = ComputeFingerprint(key);
            ArchitectureProjectSourceSnapshot snapshot;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_directories.TryGetValue(key, out DirectoryInventory? existing)
                    && existing.Fingerprint.Equals(before))
                {
                    snapshot = existing.Snapshot;
                }
                else
                {
                    snapshot = BuildDirectory(before).Snapshot;
                    _directories[key] = new DirectoryInventory(before, snapshot);
                }
            }

            // Re-validate after the sources were read and parsed. If anything changed in between,
            // neither the friend facts nor the latest write time can be trusted for this project.
            if (ComputeFingerprint(key).Equals(before)) return snapshot;
        }

        throw new IOException(
            $"Project source directory '{key}' changed during discovery; rerun the analysis.");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _directories.Clear();
        }
    }

    private DirectoryInventory BuildDirectory(DirectoryFingerprint fingerprint)
    {
        _benchmarkWorkObserver?.RecordFriendAssemblySourceDirectoryEnumerated();
        var friendAssemblies = new List<ArchitectureDiscoveredFriendAssembly>();
        foreach (FileStamp file in fingerprint.Files)
        {
            _benchmarkWorkObserver?.RecordFriendAssemblySourceFileEnumerated();
            string sourceText = ReadSourceText(file.Path);
            _benchmarkWorkObserver?.RecordFriendAssemblySourceFileParse();
            friendAssemblies.AddRange(
                ArchitectureProjectFileParser.ParseSourceFriendAssembliesFromText(file.Path, sourceText));
        }

        DateTime? latestWriteTimeUtc = fingerprint.Files.Count == 0
            ? null
            : fingerprint.Files.Max(file => file.Version.WriteTimeUtc);
        return new DirectoryInventory(
            fingerprint, new ArchitectureProjectSourceSnapshot(friendAssemblies, latestWriteTimeUtc));
    }

    private DirectoryFingerprint ComputeFingerprint(string directory)
    {
        if (!_fileSystem.DirectoryExists(directory)) return DirectoryFingerprint.Empty;

        return new DirectoryFingerprint(
            _fileSystem.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(file => !ArchitectureProjectFileParser.IsUnderBuildOutputDirectory(directory, file))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file, StringComparer.Ordinal)
                .Select(file => new FileStamp(file, ArchitectureSourceFileVersion.Read(_fileSystem, file)))
                .ToArray());
    }

    private string ReadSourceText(string file)
    {
        if (_sourceTextCache is not null && ReferenceEquals(_sourceTextCache.FileSystem, _fileSystem))
        {
            return _sourceTextCache.GetOrRead(
                file,
                _benchmarkWorkObserver,
                () => _benchmarkWorkObserver?.RecordFriendAssemblySourceFileRead());
        }

        _benchmarkWorkObserver?.RecordFriendAssemblySourceFileRead();
        return _fileSystem.ReadAllText(file);
    }

    private sealed record FileStamp(string Path, ArchitectureSourceFileVersion Version);

    private sealed class DirectoryFingerprint(IReadOnlyList<FileStamp> files) : IEquatable<DirectoryFingerprint>
    {
        public static DirectoryFingerprint Empty { get; } = new([]);

        public IReadOnlyList<FileStamp> Files => files;

        public bool Equals(DirectoryFingerprint? other)
        {
            if (other is null || files.Count != other.Files.Count) return false;
            for (int index = 0; index < files.Count; index++)
            {
                FileStamp left = files[index];
                FileStamp right = other.Files[index];
                if (!string.Equals(left.Path, right.Path, StringComparison.Ordinal)
                    || !left.Version.Equals(right.Version))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj)
        {
            return obj is DirectoryFingerprint other && Equals(other);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            foreach (FileStamp file in files)
            {
                hash.Add(file.Path, StringComparer.Ordinal);
                hash.Add(file.Version);
            }

            return hash.ToHashCode();
        }
    }

    private sealed record DirectoryInventory(
        DirectoryFingerprint Fingerprint, ArchitectureProjectSourceSnapshot Snapshot);
}
