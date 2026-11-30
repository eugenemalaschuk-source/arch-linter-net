using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Scanning;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ArchLinterNet.Core.Execution;

internal sealed record ArchitectureMethodBodyPreparation(
    IReadOnlyList<string> SourceFilePaths,
    CSharpCompilation? Compilation,
    string? SourceAssemblyHint,
    string? FallbackReason);

internal sealed record MethodBodyProjectOwnership(
    ArchitectureDiscoveredProject? Project,
    string? UnknownReason);

// Immutable source/build/Roslyn inputs are shared only for the lifetime of one analysis session.
// The session treats repository inputs as a snapshot; callers should create a new session after
// changing source files or project metadata.
// Rule patterns, execution contexts, ignores, diagnostics, and IL matches stay with each checker call.
internal sealed class ArchitectureMethodBodyPreparationCache : IDisposable
{
    private const string DefaultParseOptionsIdentity = "CSharpParseOptions.Default";

    private readonly Lock _gate = new();

    private readonly Dictionary<SourceInventoryKey, Lazy<SourceInventory>> _sourceInventories = new();

    private readonly Dictionary<SourceInventoryKey, Lazy<MethodBodyProjectOwnership>> _owners = new();

    private readonly Dictionary<ProjectContextKey, Lazy<ArchitectureProjectRoslynResolution>> _projectContexts = new();

    private readonly Dictionary<SyntaxTreeKey, Lazy<IReadOnlyList<SyntaxTree>>> _syntaxTrees = new();

    private readonly Dictionary<CompilationKey, Lazy<CSharpCompilation>> _compilations = new();

    private readonly IArchitectureFileSystem _fileSystem;

    private readonly ArchitectureSourceTextCache? _sourceTextCache;

    private readonly IArchitectureAssemblyLoader _assemblyLoader;

    private readonly ArchitectureProjectRoslynContextResolver _projectRoslynContextResolver = new();

    private bool _disposed;

    internal ArchitectureMethodBodyPreparationCache(
        IArchitectureFileSystem? fileSystem = null,
        IArchitectureAssemblyLoader? assemblyLoader = null,
        ArchitectureSourceTextCache? sourceTextCache = null)
    {
        _fileSystem = fileSystem ?? ArchitectureFileSystem.Real;
        _assemblyLoader = assemblyLoader ?? ArchitectureAssemblyLoader.Real;
        _sourceTextCache = sourceTextCache;
    }

    public ArchitectureMethodBodyPreparation Prepare(
        string repositoryRoot,
        ArchitectureLayer sourceLayer,
        string[]? sourceRoots,
        IReadOnlyList<string>? preprocessorSymbols,
        ProjectDiscoveryResult? projectDiscovery,
        string buildConfiguration,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inventoryKey = SourceInventoryKey.Create(repositoryRoot, sourceLayer, sourceRoots);
        SourceInventory inventory = GetOrCreate(
            _sourceInventories,
            inventoryKey,
            () => new SourceInventory(ArchitectureSourceScanner.FindMatchingSourceFileInputs(
                repositoryRoot,
                sourceLayer,
                sourceRoots,
                _fileSystem,
                cancellationToken,
                benchmarkWorkObserver,
                _sourceTextCache)));
        cancellationToken.ThrowIfCancellationRequested();

        if (inventory.SourceFilePaths.Count == 0)
        {
            return new ArchitectureMethodBodyPreparation(Array.Empty<string>(), null, null, null);
        }

        ArchitectureDiscoveredProject? owner = null;
        string? sourceAssemblyHint = null;
        string? fallbackReason = null;
        string? ownerProjectPath = null;
        IReadOnlyList<string>? explicitReferencePaths = null;

        if (projectDiscovery is { DiscoveredProjects.Count: > 0 })
        {
            MethodBodyProjectOwnership ownership = GetOrCreate(
                _owners,
                inventoryKey,
                () => ResolveOwningProject(
                    repositoryRoot,
                    projectDiscovery.DiscoveredProjects,
                    inventory.SourceFiles,
                    buildConfiguration,
                    cancellationToken,
                    benchmarkWorkObserver));

            owner = ownership.Project;
            if (owner is null)
            {
                fallbackReason = ownership.UnknownReason
                    ?? "no single discovered project owns this contract's source files (files span zero or multiple discovered project directories)";
            }
            else
            {
                string resolvedProjectPath = Path.GetFullPath(Path.Combine(repositoryRoot, owner.Path));
                ArchitectureProjectRoslynResolution resolution = ResolveProjectContext(
                    repositoryRoot, owner, buildConfiguration, cancellationToken, benchmarkWorkObserver);

                if (resolution.Succeeded
                    && CompileOwnsAllSourceFiles(repositoryRoot, resolution.Context!, inventory.SourceFiles, cancellationToken))
                {
                    sourceAssemblyHint = owner.AssemblyName;
                    ownerProjectPath = resolvedProjectPath;
                    explicitReferencePaths = resolution.Context!.ReferenceAssemblyPaths;
                }
                else if (!resolution.Succeeded)
                {
                    fallbackReason =
                        $"project '{owner.Path}' could not be evaluated for project-aware Roslyn analysis: {resolution.FailureReason}";
                }
                else
                {
                    owner = null;
                    fallbackReason = "evaluated project compile inventory does not contain all of this contract's source files";
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool hasExplicitReferencePaths = explicitReferencePaths is { Count: > 0 };
        IReadOnlyList<string> referencePaths = hasExplicitReferencePaths
            ? explicitReferencePaths!.Where(_fileSystem.FileExists).ToArray()
            : RoslynCompilationFactory.GetDefaultReferenceAssemblyPaths(_fileSystem, _assemblyLoader);

        SyntaxTreeKey syntaxTreeKey = new(
            inventory.ContentIdentity,
            DefaultParseOptionsIdentity,
            CreateSymbolsIdentity(preprocessorSymbols));

        IReadOnlyList<SyntaxTree> syntaxTrees = GetOrCreate(
            _syntaxTrees,
            syntaxTreeKey,
            () => RoslynCompilationFactory.ParseMethodBodySourceFiles(
                inventory.SourceFiles,
                preprocessorSymbols,
                cancellationToken,
                benchmarkWorkObserver));
        CompilationKey compilationKey = new(
            syntaxTreeKey,
            CreateStringListIdentity(referencePaths),
            CreateBuildContextIdentity(ownerProjectPath, buildConfiguration, owner?.TargetFrameworks),
            hasExplicitReferencePaths);

        CSharpCompilation compilation = GetOrCreate(
            _compilations,
            compilationKey,
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                CSharpCompilation result = RoslynCompilationFactory.CreateMethodBodyCompilation(
                    "ArchitectureSourceScanner", syntaxTrees, referencePaths, _fileSystem);
                benchmarkWorkObserver?.RecordMethodBodyCompilation(result.SyntaxTrees.Length);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            });

        return new ArchitectureMethodBodyPreparation(
            inventory.SourceFilePaths, compilation, sourceAssemblyHint, fallbackReason);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _sourceInventories.Clear();
            _owners.Clear();
            _projectContexts.Clear();
            _syntaxTrees.Clear();
            _compilations.Clear();
        }
    }

    private TValue GetOrCreate<TKey, TValue>(
        Dictionary<TKey, Lazy<TValue>> cache,
        TKey key,
        Func<TValue> factory)
        where TKey : notnull
    {
        Lazy<TValue> value;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!cache.TryGetValue(key, out value!))
            {
                value = new Lazy<TValue>(factory, LazyThreadSafetyMode.ExecutionAndPublication);
                cache.Add(key, value);
            }
        }

        try
        {
            TValue result = value.Value;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            return result;
        }
        catch
        {
            // A cancellation or failed preparation must not poison the session cache. Remove only
            // the entry this caller observed in case another caller has already retried it.
            lock (_gate)
            {
                if (cache.TryGetValue(key, out Lazy<TValue>? current) && ReferenceEquals(current, value))
                {
                    cache.Remove(key);
                }
            }

            throw;
        }
    }

    private MethodBodyProjectOwnership ResolveOwningProject(
        string repositoryRoot,
        IReadOnlyCollection<ArchitectureDiscoveredProject> discoveredProjects,
        IReadOnlyList<ArchitectureMethodBodySourceFile> matchedFiles,
        string buildConfiguration,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        benchmarkWorkObserver?.RecordMethodBodyOwnershipLookup();
        List<(ArchitectureDiscoveredProject Project, string Directory)> projectDirectories =
            new(discoveredProjects.Count);
        foreach (ArchitectureDiscoveredProject project in discoveredProjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            benchmarkWorkObserver?.RecordMethodBodyOwnershipProjectDirectory();
            projectDirectories.Add((project, NormalizeDirectory(Path.GetFullPath(Path.Combine(
                repositoryRoot, Path.GetDirectoryName(project.Path) ?? string.Empty)))));
        }

        HashSet<string> directoryOwnerPaths = new(StringComparer.OrdinalIgnoreCase);
        ArchitectureDiscoveredProject? directoryOwner = null;
        bool ambiguousOrMissing = false;
        foreach (ArchitectureMethodBodySourceFile sourceFile in matchedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileDirectory = NormalizeDirectory(
                Path.GetDirectoryName(Path.GetFullPath(sourceFile.Path)) ?? string.Empty);

            List<ArchitectureDiscoveredProject> bestMatches = new();
            int bestLength = -1;
            foreach ((ArchitectureDiscoveredProject candidate, string candidateDirectory) in projectDirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                benchmarkWorkObserver?.RecordMethodBodyOwnershipComparison();
                if (!fileDirectory.StartsWith(candidateDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidateDirectory.Length > bestLength)
                {
                    bestLength = candidateDirectory.Length;
                    bestMatches.Clear();
                }

                if (candidateDirectory.Length == bestLength) bestMatches.Add(candidate);
            }

            if (bestMatches.Count != 1) ambiguousOrMissing = true;
            foreach (ArchitectureDiscoveredProject bestMatch in bestMatches)
            {
                directoryOwnerPaths.Add(bestMatch.Path);
                directoryOwner ??= bestMatch;
            }
        }

        if (!ambiguousOrMissing && directoryOwnerPaths.Count == 1 && directoryOwner is not null)
        {
            return new(directoryOwner, null);
        }

        return ResolveCompileOwner(
            repositoryRoot, discoveredProjects, matchedFiles, buildConfiguration,
            directoryOwner, directoryOwnerPaths, cancellationToken, benchmarkWorkObserver);
    }

    private MethodBodyProjectOwnership ResolveCompileOwner(
        string repositoryRoot,
        IReadOnlyCollection<ArchitectureDiscoveredProject> discoveredProjects,
        IReadOnlyList<ArchitectureMethodBodySourceFile> matchedFiles,
        string buildConfiguration,
        ArchitectureDiscoveredProject? directoryOwner,
        HashSet<string> directoryOwnerPaths,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        List<(ArchitectureDiscoveredProject Project, HashSet<string> CompileFiles)> evaluated =
            new(discoveredProjects.Count);
        foreach (ArchitectureDiscoveredProject project in discoveredProjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArchitectureProjectRoslynResolution resolution = ResolveProjectContext(
                repositoryRoot, project, buildConfiguration, cancellationToken, benchmarkWorkObserver);
            if (!resolution.Succeeded || resolution.Context is null) continue;

            HashSet<string> compileFiles = new(StringComparer.OrdinalIgnoreCase);
            foreach (string sourceFile in resolution.Context.SourceFilePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                compileFiles.Add(NormalizeFullPath(repositoryRoot, sourceFile));
            }

            evaluated.Add((project, compileFiles));
        }

        if (evaluated.Count == 0)
        {
            return new(
                directoryOwnerPaths.Count == 1 ? directoryOwner : null,
                directoryOwnerPaths.Count == 1
                    ? null
                    : "no evaluated project compile inventory is available and source files span zero or multiple discovered project directories");
        }

        HashSet<string> owningProjectPaths = new(StringComparer.OrdinalIgnoreCase);
        ArchitectureDiscoveredProject? owner = null;
        foreach (ArchitectureMethodBodySourceFile sourceFile in matchedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedSourceFile = NormalizeFullPath(repositoryRoot, sourceFile.Path);
            ArchitectureDiscoveredProject? fileOwner = null;
            foreach ((ArchitectureDiscoveredProject project, HashSet<string> compileFiles) in evaluated)
            {
                if (!compileFiles.Contains(normalizedSourceFile)) continue;
                if (fileOwner is not null)
                {
                    return new(null,
                        $"source file '{sourceFile.Path}' is shared by multiple evaluated project compile inventories");
                }

                fileOwner = project;
            }

            if (fileOwner is null)
            {
                return new(null,
                    $"evaluated project compile inventories contain none of this contract's source files ('{sourceFile.Path}')");
            }

            owningProjectPaths.Add(fileOwner.Path);
            owner = fileOwner;
        }

        return owningProjectPaths.Count == 1
            ? new(owner!, null)
            : new(null, "this contract's source files have multiple evaluated project compile owners");
    }

    private ArchitectureProjectRoslynResolution ResolveProjectContext(
        string repositoryRoot,
        ArchitectureDiscoveredProject project,
        string buildConfiguration,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        string resolvedProjectPath = Path.GetFullPath(Path.Combine(repositoryRoot, project.Path));
        ProjectContextKey projectContextKey = ProjectContextKey.Create(
            resolvedProjectPath, buildConfiguration, project.TargetFrameworks);
        return GetOrCreate(
            _projectContexts,
            projectContextKey,
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                benchmarkWorkObserver?.RecordMethodBodyBuildContextResolution();
                ArchitectureProjectRoslynResolution result =
                    _projectRoslynContextResolver.Resolve(resolvedProjectPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            });
    }

    private static bool CompileOwnsAllSourceFiles(
        string repositoryRoot,
        ArchitectureProjectRoslynContext context,
        IReadOnlyList<ArchitectureMethodBodySourceFile> matchedFiles,
        CancellationToken cancellationToken)
    {
        HashSet<string> compileFiles = new(StringComparer.OrdinalIgnoreCase);
        foreach (string sourceFile in context.SourceFilePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            compileFiles.Add(NormalizeFullPath(repositoryRoot, sourceFile));
        }

        foreach (ArchitectureMethodBodySourceFile matchedFile in matchedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!compileFiles.Contains(NormalizeFullPath(repositoryRoot, matchedFile.Path))) return false;
        }

        return true;
    }

    private static string NormalizeFullPath(string repositoryRoot, string path)
    {
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(repositoryRoot, path))
            .Replace('\\', '/');
    }

    private static string NormalizeDirectory(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/') + "/";
    }

    private static string CreateSymbolsIdentity(IReadOnlyList<string>? symbols)
    {
        return symbols is { Count: > 0 } ? CreateStringListIdentity(symbols) : string.Empty;
    }

    private static string CreateStringListIdentity(IEnumerable<string> values)
    {
        return string.Join("\0", values.Select(value => $"{value.Length}:{value}"));
    }

    private static string CreateBuildContextIdentity(
        string? projectPath,
        string buildConfiguration,
        IReadOnlyList<string>? targetFrameworks)
    {
        string project = projectPath ?? string.Empty;
        string targetFrameworkIdentity = targetFrameworks is { Count: > 0 }
            ? CreateStringListIdentity(targetFrameworks)
            : string.Empty;
        return $"{project.Length}:{project}|{buildConfiguration.Length}:{buildConfiguration}|{targetFrameworkIdentity}";
    }

    private sealed class SourceInventory
    {
        public SourceInventory(IReadOnlyList<ArchitectureMethodBodySourceFile> sourceFiles)
        {
            SourceFiles = sourceFiles;
            SourceFilePaths = sourceFiles.Select(sourceFile => sourceFile.Path).ToArray();
            ContentIdentity = new SourceContentIdentity(sourceFiles);
        }

        public IReadOnlyList<string> SourceFilePaths { get; }

        public IReadOnlyList<ArchitectureMethodBodySourceFile> SourceFiles { get; }

        public SourceContentIdentity ContentIdentity { get; }
    }

    private sealed class SourceContentIdentity : IEquatable<SourceContentIdentity>
    {
        private readonly IReadOnlyList<SourceFileIdentity> _sourceFiles;

        private readonly int _hashCode;

        public SourceContentIdentity(IReadOnlyList<ArchitectureMethodBodySourceFile> sourceFiles)
        {
            _sourceFiles = sourceFiles
                .Select(sourceFile => new SourceFileIdentity(
                    sourceFile.Path,
                    Convert.ToHexString(sourceFile.Text.GetChecksum().AsSpan())))
                .ToArray();
            HashCode hash = new();
            foreach (SourceFileIdentity sourceFile in _sourceFiles)
            {
                hash.Add(sourceFile.Path, StringComparer.Ordinal);
                hash.Add(sourceFile.ContentChecksum, StringComparer.Ordinal);
            }

            _hashCode = hash.ToHashCode();
        }

        public bool Equals(SourceContentIdentity? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is null || _sourceFiles.Count != other._sourceFiles.Count) return false;

            for (int index = 0; index < _sourceFiles.Count; index++)
            {
                SourceFileIdentity left = _sourceFiles[index];
                SourceFileIdentity right = other._sourceFiles[index];
                if (!string.Equals(left.Path, right.Path, StringComparison.Ordinal)
                    || !string.Equals(left.ContentChecksum, right.ContentChecksum, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj)
        {
            return obj is SourceContentIdentity other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _hashCode;
        }

        private readonly record struct SourceFileIdentity(string Path, string ContentChecksum);
    }

    private readonly record struct SourceInventoryKey(
        string RepositoryRoot,
        string SourceRoots,
        string Namespace,
        string NamespaceSuffix,
        string Exclusions)
    {
        public static SourceInventoryKey Create(string repositoryRoot, ArchitectureLayer sourceLayer, string[]? sourceRoots)
        {
            string[] roots = sourceRoots ?? ["src", "tests"];
            string exclusions = CreateStringListIdentity(sourceLayer.Exclude
                .Select(exclusion => CreateStringListIdentity([exclusion.Namespace, exclusion.NamespaceSuffix]))
                .OrderBy(identity => identity, StringComparer.Ordinal));
            return new SourceInventoryKey(
                Path.GetFullPath(repositoryRoot),
                CreateStringListIdentity(roots),
                sourceLayer.Namespace,
                sourceLayer.NamespaceSuffix,
                exclusions);
        }
    }

    private readonly record struct ProjectContextKey(string ProjectPath, string Configuration, string TargetFrameworks)
    {
        public static ProjectContextKey Create(
            string projectPath,
            string configuration,
            IReadOnlyList<string> targetFrameworks)
        {
            return new ProjectContextKey(
                projectPath,
                configuration,
                CreateStringListIdentity(targetFrameworks));
        }
    }

    private readonly record struct SyntaxTreeKey(
        SourceContentIdentity Source,
        string ParseOptions,
        string PreprocessorSymbols);

    private readonly record struct CompilationKey(
        SyntaxTreeKey SyntaxTrees,
        string ReferencePaths,
        string BuildContext,
        bool UsesExplicitReferencePaths);
}
