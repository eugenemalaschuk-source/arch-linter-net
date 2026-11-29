using System.Reflection;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Reporting;

namespace ArchLinterNet.Core.Execution;

public sealed class ArchitectureAnalysisContext : IDisposable
{
    private readonly IArchitectureAssemblyLoadScope? _isolatedLoadScope;
    private readonly HashSet<string> _consumedInputPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _consumedInputPathsGate = new();
    private readonly List<IDisposable> _runScopedResources = new();
    private readonly Lock _runScopedResourcesGate = new();
    private bool _disposed;

    public ArchitectureAnalysisContext(
        string repositoryRoot,
        IReadOnlyCollection<Assembly> targetAssemblies,
        IReadOnlyCollection<string> missingAssemblyNames,
        IReadOnlyCollection<string> assemblyProbingPaths,
        IReadOnlyCollection<ArchitectureProjectDiscoveryDiagnostic>? discoveryDiagnostics = null,
        ProjectDiscoveryResult? projectDiscovery = null,
        IArchitectureAssemblyLoadScope? isolatedLoadScope = null,
        IReadOnlyCollection<string>? selectedAssemblyArtifactPaths = null)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            throw new ArgumentException("Repository root must be provided.", nameof(repositoryRoot));
        }

        RepositoryRoot = repositoryRoot;
        TargetAssemblies = targetAssemblies?.Where(assembly => assembly != null).Distinct().ToArray()
                           ?? throw new ArgumentNullException(nameof(targetAssemblies));
        MissingAssemblyNames = missingAssemblyNames ?? Array.Empty<string>();
        AssemblyProbingPaths = assemblyProbingPaths ?? Array.Empty<string>();
        DiscoveryDiagnostics = discoveryDiagnostics ?? Array.Empty<ArchitectureProjectDiscoveryDiagnostic>();
        ProjectDiscovery = projectDiscovery;
        // Expose the canonical project files consumed by discovery without making callers in
        // Core.Validation depend on Core.Discovery's result/model types. Hosts use this inventory
        // to ensure a report target cannot overwrite an input that was read for this analysis.
        DiscoveredProjectPaths = projectDiscovery?.DiscoveredProjects
            .Select(project => Path.GetFullPath(Path.Combine(repositoryRoot, project.Path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()
            ?? Array.Empty<string>();
        _isolatedLoadScope = isolatedLoadScope;
        SelectedAssemblyArtifactPaths = (selectedAssemblyArtifactPaths ?? targetAssemblies
                .Select(SafeAssemblyLocation)
                .Where(static path => path is not null)
                .Cast<string>())
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string RepositoryRoot { get; }

    public IReadOnlyCollection<Assembly> TargetAssemblies { get; }

    public IReadOnlyCollection<string> MissingAssemblyNames { get; }

    public IReadOnlyCollection<string> AssemblyProbingPaths { get; }

    public IReadOnlyCollection<ArchitectureProjectDiscoveryDiagnostic> DiscoveryDiagnostics { get; }

    public ProjectDiscoveryResult? ProjectDiscovery { get; }

    public IReadOnlyList<string> DiscoveredProjectPaths { get; }

    // ResolutionResult supplies exact selected paths (including post-build LoadFromStream
    // assemblies). These are physical files, not Assembly.Location-derived guesses.
    internal IReadOnlyList<string> SelectedAssemblyArtifactPaths { get; }

    // Maps the actual CLR assembly instance to the exact artifact selected by resolution. This
    // survives stream loading, where Assembly.Location is intentionally empty.
    internal IReadOnlyDictionary<Assembly, string> ResolvedAssemblyArtifactPaths { get; init; } =
        new Dictionary<Assembly, string>();

    internal IReadOnlyList<ArchitectureLoadedAssemblyArtifact> LoadedAssemblyArtifacts =>
        (_isolatedLoadScope as IArchitectureAssemblyLoadScopeArtifactInventory)?.LoadedAssemblyArtifacts.ToArray()
        ?? Array.Empty<ArchitectureLoadedAssemblyArtifact>();

    internal bool TryGetResolvedAssemblyArtifactPath(Assembly assembly, out string artifactPath)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        if (ResolvedAssemblyArtifactPaths.TryGetValue(assembly, out string? resolved))
        {
            artifactPath = Path.GetFullPath(resolved);
            return true;
        }

        string? location = SafeAssemblyLocation(assembly);
        if (location is not null)
        {
            artifactPath = location;
            return true;
        }

        artifactPath = string.Empty;
        return false;
    }

    // Cache evidence alone needs the eager local reference closure. Keep it out of ordinary
    // post-build resolution so a cache-disabled run retains the historical lazy-load behavior.
    internal bool MaterializeCacheArtifactReferences(CancellationToken cancellationToken)
    {
        // Assembly.Load/Assembly.LoadFrom can expose mutable path-backed assemblies and lazily
        // load arbitrary default-context references. Until that path has the same exact-byte
        // inventory as the isolated scope, it cannot authorize a cache hit or publication.
        return _isolatedLoadScope is IArchitectureAssemblyLoadScopeArtifactInventory inventory
            && inventory.MaterializeProbingPathReferences(
                TargetAssemblies,
                maximumAdditionalArtifactCount: 256,
                maximumAdditionalArtifactBytes: 512L * 1024 * 1024,
                cancellationToken: cancellationToken);
    }

    // The session receives this one shared recorder when it creates lazily-materialized indexes.
    // ArchitectureAnalysisSnapshot projects the values through its immutable public counters.
    internal AnalysisSessionProfilingCounters ProfilingCounters { get; } = new();

    // Set only by the internal benchmark entry point. The observer is invocation-owned and passed
    // down explicitly to the exact Core operations under measurement.
    internal BenchmarkWorkObserver? BenchmarkWorkObserver { get; init; }

    // One run's bounded source-text snapshot. Discovery, declared-type facts and method-body
    // preparation share it so equivalent reads happen once; the owning setup service registers it
    // as a run-scoped resource, so it is released when this context is disposed.
    internal ArchitectureSourceTextCache? SourceTextCache { get; init; }

    internal void RecordConsumedInputPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        lock (_consumedInputPathsGate)
        {
            foreach (string path in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                _consumedInputPaths.Add(Path.GetFullPath(path));
            }
        }
    }

    internal IReadOnlyList<string> GetConsumedInputPaths()
    {
        lock (_consumedInputPathsGate)
        {
            return _consumedInputPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }
    }

    internal void RegisterRunScopedResource(IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (_runScopedResourcesGate)
        {
            if (_disposed)
            {
                resource.Dispose();
                return;
            }

            _runScopedResources.Add(resource);
        }
    }

    // Set once by ArchitectureRunnerSetupService at construction time. Deep type/IL/source scanning
    // and fact-index materialization code (spread across many ArchitectureAnalysisSession partial-
    // class files) reads this to check cancellation at its own natural per-file/per-type loop
    // boundaries, instead of every one of those methods taking a CancellationToken parameter.
    public CancellationToken CancellationToken { get; init; }

    // Resolved, always-valid effective degree of bounded parallel scanning for this run (see
    // MaxParallelismResolver). Defaults to 0 (unset) when a caller constructs this context
    // directly without going through ArchitectureRunnerSetupService — BoundedParallelPartitionRunner
    // treats any value <= 1 as "run sequentially," so an unset value degrades safely rather than
    // parallelizing unexpectedly.
    public int MaxParallelism { get; init; }

    // Profiling is an optional observer shared with the expression matcher so selector timing can
    // be attributed without changing ordinary validation work.
    internal ValidationTiming? Timing { get; init; }

    public void Dispose()
    {
        IDisposable[] runScopedResources;
        lock (_runScopedResourcesGate)
        {
            if (_disposed) return;
            _disposed = true;
            runScopedResources = _runScopedResources.ToArray();
            _runScopedResources.Clear();
        }

        foreach (IDisposable resource in runScopedResources)
        {
            resource.Dispose();
        }

        _isolatedLoadScope?.Dispose();
    }

    private static string? SafeAssemblyLocation(Assembly assembly)
    {
        try
        {
            return string.IsNullOrEmpty(assembly.Location) ? null : assembly.Location;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
