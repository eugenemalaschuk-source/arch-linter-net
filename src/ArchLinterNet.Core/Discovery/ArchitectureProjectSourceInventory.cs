using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.Discovery;

// Per-discovery cache keyed by project directory. Shared roots (for example Unity-generated
// project files that all live at the repository root) enumerate, read and parse each source file
// once, and the staleness check reuses the same enumeration instead of walking the directory again.
// The inventory owns no process-global state and is disposed when discovery finishes.
internal sealed class ArchitectureProjectSourceInventory : IDisposable
{
    private readonly IArchitectureFileSystem _fileSystem;
    private readonly ArchitectureSourceTextCache? _sourceTextCache;
    private readonly BenchmarkWorkObserver? _benchmarkWorkObserver;
    // Path identity must follow the host file system. On case-sensitive systems Domain and domain
    // are different directories; merging them would mix friend facts and write times.
    private static readonly StringComparer _directoryComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, Lazy<DirectoryInventory>> _directories = new(_directoryComparer);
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

    internal IReadOnlyList<ArchitectureDiscoveredFriendAssembly> GetFriendAssemblies(string projectDirectory)
    {
        return GetDirectory(projectDirectory).FriendAssemblies;
    }

    internal DateTime GetLatestSourceWriteTimeUtc(string projectDirectory, string projectFilePath)
    {
        DateTime latest = _fileSystem.GetLastWriteTimeUtc(projectFilePath);
        DateTime? directoryLatest = GetDirectory(projectDirectory).LatestSourceWriteTimeUtc;
        return directoryLatest is { } candidate && candidate > latest ? candidate : latest;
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

    private DirectoryInventory GetDirectory(string projectDirectory)
    {
        string key = Path.GetFullPath(projectDirectory);
        Lazy<DirectoryInventory> inventory;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_directories.TryGetValue(key, out inventory!))
            {
                inventory = new Lazy<DirectoryInventory>(
                    () => BuildDirectory(key), LazyThreadSafetyMode.ExecutionAndPublication);
                _directories.Add(key, inventory);
            }
        }

        return inventory.Value;
    }

    private DirectoryInventory BuildDirectory(string directory)
    {
        if (!_fileSystem.DirectoryExists(directory))
        {
            return new DirectoryInventory([], latestSourceWriteTimeUtc: null);
        }

        _benchmarkWorkObserver?.RecordFriendAssemblySourceDirectoryEnumerated();
        var files = _fileSystem.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(file => !ArchitectureProjectFileParser.IsUnderBuildOutputDirectory(directory, file))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<ArchitectureDiscoveredFriendAssembly> friendAssemblies = new();
        foreach (string file in files)
        {
            _benchmarkWorkObserver?.RecordFriendAssemblySourceFileEnumerated();
            string sourceText = ReadSourceText(file);
            _benchmarkWorkObserver?.RecordFriendAssemblySourceFileParse();
            friendAssemblies.AddRange(
                ArchitectureProjectFileParser.ParseSourceFriendAssembliesFromText(file, sourceText));
        }

        // Write times are materialized only when the caller actually runs the stale-output check,
        // so metadata-only discovery does not pay for a stat pass it never consumes.
        Lazy<DateTime?> latestWriteTime = new(
            () => ComputeLatestWriteTimeUtc(files), LazyThreadSafetyMode.ExecutionAndPublication);
        return new DirectoryInventory(friendAssemblies, latestWriteTime);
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

    private DateTime? ComputeLatestWriteTimeUtc(IReadOnlyList<string> files)
    {
        DateTime? latest = null;
        foreach (string file in files)
        {
            DateTime writeTime = _fileSystem.GetLastWriteTimeUtc(file);
            if (latest is null || writeTime > latest) latest = writeTime;
        }

        return latest;
    }

    private sealed class DirectoryInventory
    {
        private readonly Lazy<DateTime?> _latestWriteTimeUtc;

        public DirectoryInventory(
            IReadOnlyList<ArchitectureDiscoveredFriendAssembly> friendAssemblies,
            Lazy<DateTime?> latestWriteTimeUtc)
        {
            FriendAssemblies = friendAssemblies;
            _latestWriteTimeUtc = latestWriteTimeUtc;
        }

        public DirectoryInventory(
            IReadOnlyList<ArchitectureDiscoveredFriendAssembly> friendAssemblies,
            DateTime? latestSourceWriteTimeUtc)
            : this(friendAssemblies, new Lazy<DateTime?>(() => latestSourceWriteTimeUtc))
        {
        }

        public IReadOnlyList<ArchitectureDiscoveredFriendAssembly> FriendAssemblies { get; }

        public DateTime? LatestSourceWriteTimeUtc => _latestWriteTimeUtc.Value;
    }
}
