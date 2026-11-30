using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Discovery.Abstractions;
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

    private readonly IArchitectureProjectRoslynContextResolver _projectRoslynContextResolver;

    private bool _disposed;

    internal ArchitectureMethodBodyPreparationCache(
        IArchitectureFileSystem? fileSystem = null,
        IArchitectureAssemblyLoader? assemblyLoader = null,
        ArchitectureSourceTextCache? sourceTextCache = null,
        IArchitectureProjectRoslynContextResolver? projectRoslynContextResolver = null)
    {
        _fileSystem = fileSystem ?? ArchitectureFileSystem.Real;
        _assemblyLoader = assemblyLoader ?? ArchitectureAssemblyLoader.Real;
        _sourceTextCache = sourceTextCache;
        _projectRoslynContextResolver = projectRoslynContextResolver ?? new ArchitectureProjectRoslynContextResolver();
    }

    public ArchitectureMethodBodyPreparation Prepare(
        string repositoryRoot,
        ArchitectureLayer sourceLayer,
        string[]? sourceRoots,
        IReadOnlyList<string>? preprocessorSymbols,
        ProjectDiscoveryResult? projectDiscovery,
        string buildConfiguration,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        string? targetFramework = null)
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
                    projectDiscovery,
                    inventory.SourceFiles,
                    buildConfiguration,
                    targetFramework,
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
                // Preserve the pre-compile-inventory identity: the resolved owner is established before
                // MSBuild evaluation, including the legacy directory-only fallback with no inventory.
                sourceAssemblyHint = owner.AssemblyName;
                string resolvedProjectPath = Path.GetFullPath(Path.Combine(repositoryRoot, owner.Path));
                ownerProjectPath = resolvedProjectPath;
                ArchitectureProjectRoslynResolution resolution = ResolveProjectContext(
                    repositoryRoot, owner, buildConfiguration, targetFramework, projectDiscovery,
                    cancellationToken, benchmarkWorkObserver);

                if (resolution.Succeeded)
                {
                    explicitReferencePaths = resolution.Context!.ReferenceAssemblyPaths;
                }
                else
                {
                    fallbackReason =
                        $"project '{owner.Path}' could not be evaluated for project-aware Roslyn analysis: {resolution.FailureReason}";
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
        ProjectDiscoveryResult projectDiscovery,
        IReadOnlyList<ArchitectureMethodBodySourceFile> matchedFiles,
        string buildConfiguration,
        string? targetFramework,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        benchmarkWorkObserver?.RecordMethodBodyOwnershipLookup();
        IReadOnlyCollection<ArchitectureDiscoveredProject> discoveredProjects = projectDiscovery.DiscoveredProjects;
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
        bool directoryOwnerUnverifiable = false;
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

            // Directory matches are retained only for the all-inventories-unavailable fallback.
            // They are never proof of exclusive compile ownership: every file must have exactly one
            // nearest owner and all files must resolve to the same owner.
            if (bestMatches.Count == 1)
            {
                directoryOwnerPaths.Add(bestMatches[0].Path);
                directoryOwner ??= bestMatches[0];
            }
            else
            {
                directoryOwnerUnverifiable = true;
            }
        }

        return ResolveCompileOwner(
            repositoryRoot, projectDiscovery, matchedFiles, buildConfiguration, targetFramework,
            directoryOwner, directoryOwnerPaths, directoryOwnerUnverifiable,
            cancellationToken, benchmarkWorkObserver);
    }

    private MethodBodyProjectOwnership ResolveCompileOwner(
        string repositoryRoot,
        ProjectDiscoveryResult projectDiscovery,
        IReadOnlyList<ArchitectureMethodBodySourceFile> matchedFiles,
        string buildConfiguration,
        string? targetFramework,
        ArchitectureDiscoveredProject? directoryOwner,
        HashSet<string> directoryOwnerPaths,
        bool directoryOwnerUnverifiable,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        // A null compile-file set means 'Unknown': the project could not be evaluated, so it cannot
        // be ruled out as a potential owner of a linked or shared source file.
        List<(ArchitectureDiscoveredProject Project, HashSet<string>? CompileFiles)> candidates =
            new(projectDiscovery.DiscoveredProjects.Count);
        List<string> unevaluatedProjects = new();
        foreach (ArchitectureDiscoveredProject project in projectDiscovery.DiscoveredProjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string projectPath = Path.GetFullPath(Path.Combine(repositoryRoot, project.Path));
            string? discoveredFramework = ResolveDiscoveredTargetFramework(
                repositoryRoot, project, buildConfiguration, projectDiscovery.ResolvedAssemblyPathsByNormalizedProjectPath);
            if (SelectTargetFramework(
                    projectPath, project.TargetFrameworks, targetFramework, discoveredFramework,
                    out string? contextFailure) is null)
            {
                return new(null, $"compile ownership cannot be verified: {contextFailure}");
            }

            ArchitectureProjectRoslynResolution resolution = ResolveProjectContext(
                repositoryRoot, project, buildConfiguration, targetFramework, projectDiscovery,
                cancellationToken, benchmarkWorkObserver);
            if (!resolution.Succeeded || resolution.Context is null)
            {
                candidates.Add((project, null));
                unevaluatedProjects.Add(project.Path);
                continue;
            }

            HashSet<string> compileFiles = new(StringComparer.OrdinalIgnoreCase);
            foreach (string sourceFile in resolution.Context.SourceFilePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                compileFiles.Add(NormalizeFullPath(repositoryRoot, sourceFile));
            }

            candidates.Add((project, compileFiles));
        }

        string unverifiableReason = unevaluatedProjects.Count == 0
            ? string.Empty
            : $"compile ownership cannot be verified because evaluation failed for '{string.Join("', '", unevaluatedProjects)}'";

        if (unevaluatedProjects.Count == candidates.Count)
        {
            bool hasSingleDirectoryOwner = directoryOwnerPaths.Count == 1
                && directoryOwner is not null
                && !directoryOwnerUnverifiable;
            return new(
                hasSingleDirectoryOwner ? directoryOwner : null,
                hasSingleDirectoryOwner
                    ? null
                    : "no evaluated project compile inventory is available and source files span zero, ambiguous, or multiple discovered project directories");
        }

        HashSet<string> owningProjectPaths = new(StringComparer.OrdinalIgnoreCase);
        ArchitectureDiscoveredProject? owner = null;
        foreach (ArchitectureMethodBodySourceFile sourceFile in matchedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedSourceFile = NormalizeFullPath(repositoryRoot, sourceFile.Path);
            List<ArchitectureDiscoveredProject> fileOwners = new();
            foreach ((ArchitectureDiscoveredProject project, HashSet<string>? compileFiles) in candidates)
            {
                if (compileFiles?.Contains(normalizedSourceFile) == true) fileOwners.Add(project);
            }

            if (fileOwners.Count > 1)
            {
                return new(null,
                    $"source file '{sourceFile.Path}' is shared by multiple evaluated project compile inventories");
            }

            if (fileOwners.Count == 0)
            {
                return new(null, unevaluatedProjects.Count > 0
                    ? $"{unverifiableReason}; no evaluated inventory contains '{sourceFile.Path}'"
                    : $"evaluated project compile inventories contain none of this contract's source files ('{sourceFile.Path}')");
            }

            owningProjectPaths.Add(fileOwners[0].Path);
            owner = fileOwners[0];
        }

        if (unevaluatedProjects.Count > 0) return new(null, unverifiableReason);

        return owningProjectPaths.Count == 1
            ? new(owner!, null)
            : new(null, "this contract's source files have multiple evaluated project compile owners");
    }

    private ArchitectureProjectRoslynResolution ResolveProjectContext(
        string repositoryRoot,
        ArchitectureDiscoveredProject project,
        string buildConfiguration,
        string? targetFramework,
        ProjectDiscoveryResult projectDiscovery,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        string resolvedProjectPath = Path.GetFullPath(Path.Combine(repositoryRoot, project.Path));
        string? discoveredFramework = ResolveDiscoveredTargetFramework(
            repositoryRoot, project, buildConfiguration, projectDiscovery.ResolvedAssemblyPathsByNormalizedProjectPath);
        string? selectedFramework = SelectTargetFramework(
            resolvedProjectPath, project.TargetFrameworks, targetFramework, discoveredFramework,
            out string? failureReason);
        if (selectedFramework is null)
        {
            return ArchitectureProjectRoslynResolution.Failure(failureReason!);
        }

        var projectContextKey = ProjectContextKey.Create(
            resolvedProjectPath, buildConfiguration, [selectedFramework]);
        return GetOrCreate(
            _projectContexts,
            projectContextKey,
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                benchmarkWorkObserver?.RecordMethodBodyBuildContextResolution();
                ArchitectureProjectRoslynResolution result = _projectRoslynContextResolver.Resolve(
                    resolvedProjectPath, buildConfiguration, selectedFramework, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            });
    }

    private static string? SelectTargetFramework(
        string projectPath,
        IReadOnlyList<string> declaredFrameworks,
        string? requestedFramework,
        string? discoveredFramework,
        out string? failureReason)
    {
        if (declaredFrameworks.Count == 0)
        {
            failureReason = $"project '{projectPath}' declares no target framework";
            return null;
        }

        if (!string.IsNullOrWhiteSpace(requestedFramework))
        {
            string? requestedMatch = declaredFrameworks.FirstOrDefault(framework =>
                string.Equals(framework, requestedFramework, StringComparison.OrdinalIgnoreCase));
            if (requestedMatch is null)
            {
                failureReason = $"analysis.target_framework '{requestedFramework}' is not declared by project '{projectPath}'";
                return null;
            }

            failureReason = null;
            return requestedMatch;
        }

        if (!string.IsNullOrWhiteSpace(discoveredFramework))
        {
            string? discoveredMatch = declaredFrameworks.FirstOrDefault(framework =>
                string.Equals(framework, discoveredFramework, StringComparison.OrdinalIgnoreCase));
            if (discoveredMatch is not null)
            {
                failureReason = null;
                return discoveredMatch;
            }
        }

        if (declaredFrameworks.Count == 1)
        {
            failureReason = null;
            return declaredFrameworks[0];
        }

        failureReason = $"project '{projectPath}' is multi-targeted and neither analysis.target_framework nor a " +
            "unique discovered build output selects a single compile inventory";
        return null;
    }

    private static string? ResolveDiscoveredTargetFramework(
        string repositoryRoot,
        ArchitectureDiscoveredProject project,
        string buildConfiguration,
        IReadOnlyDictionary<string, string> resolvedAssemblyPathsByProject)
    {
        string normalizedProjectPath = ProjectPathNormalizer.Normalize(
            Path.GetRelativePath(repositoryRoot, Path.GetFullPath(Path.Combine(repositoryRoot, project.Path))));
        if (!resolvedAssemblyPathsByProject.TryGetValue(normalizedProjectPath, out string? assemblyPath))
        {
            return null;
        }

        string[] segments = assemblyPath.Replace('\\', '/').Split('/');
        for (int index = 1; index < segments.Length - 1; index++)
        {
            if (!string.Equals(segments[index - 1], buildConfiguration, StringComparison.OrdinalIgnoreCase)) continue;
            string? match = project.TargetFrameworks.FirstOrDefault(framework =>
                string.Equals(framework, segments[index], StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return null;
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
