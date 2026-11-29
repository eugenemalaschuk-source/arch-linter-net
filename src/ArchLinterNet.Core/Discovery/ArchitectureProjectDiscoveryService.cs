using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery.Abstractions;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;

namespace ArchLinterNet.Core.Discovery;

public sealed class ArchitectureProjectDiscoveryService : IArchitectureProjectDiscoveryService
{

    private readonly IArchitectureFileSystem _fileSystem;
    private readonly IArchitectureProjectFileParser _projectFileParser;
    private readonly IArchitectureSolutionParser _solutionParser;

    public ArchitectureProjectDiscoveryService()
        : this(ArchitectureFileSystem.Real)
    {
    }

    public ArchitectureProjectDiscoveryService(IArchitectureFileSystem fileSystem)
        : this(fileSystem, new ArchitectureSolutionParser(), new ArchitectureProjectFileParser())
    {
    }

    internal ArchitectureProjectDiscoveryService(
        IArchitectureFileSystem fileSystem,
        IArchitectureSolutionParser solutionParser,
        IArchitectureProjectFileParser projectFileParser)
    {
        _fileSystem = fileSystem;
        _solutionParser = solutionParser;
        _projectFileParser = projectFileParser;
    }

    public ProjectDiscoveryResult ResolveAndApply(
        ArchitectureContractDocument document,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        CancellationToken cancellationToken = default)
    {
        ProjectDiscoveryResult discovery = ResolveFromDocument(
            document, repositoryRoot, resolveAssemblyOutputs, cancellationToken);
        ApplyDiscoveryResult(document.Analysis, discovery);
        return discovery;
    }

    internal ProjectDiscoveryResult ResolveAndApply(
        ArchitectureContractDocument document,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        BenchmarkWorkObserver benchmarkWorkObserver,
        CancellationToken cancellationToken)
    {
        return ResolveAndApply(
            document, repositoryRoot, resolveAssemblyOutputs, benchmarkWorkObserver,
            sourceTextCache: null, cancellationToken);
    }

    internal ProjectDiscoveryResult ResolveAndApply(
        ArchitectureContractDocument document,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureSourceTextCache? sourceTextCache,
        CancellationToken cancellationToken)
    {
        ProjectDiscoveryResult discovery = ResolveFromDocument(
            document, repositoryRoot, resolveAssemblyOutputs, benchmarkWorkObserver, sourceTextCache,
            cancellationToken);
        ApplyDiscoveryResult(document.Analysis, discovery);
        return discovery;
    }

    public ProjectDiscoveryResult ResolveFromDocument(
        ArchitectureContractDocument document,
        string repositoryRoot,
        bool resolveAssemblyOutputs = true,
        CancellationToken cancellationToken = default)
    {
        return ResolveFromDocument(document, repositoryRoot, resolveAssemblyOutputs,
            null, null, cancellationToken);
    }

    private ProjectDiscoveryResult ResolveFromDocument(
        ArchitectureContractDocument document,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureSourceTextCache? sourceTextCache,
        CancellationToken cancellationToken)
    {
        ArchitectureAnalysisConfiguration analysis = document.Analysis;
        bool hasSolution = !string.IsNullOrWhiteSpace(analysis.Solution);
        bool hasExplicitProjects = analysis.Projects.Count > 0;

        if (!hasSolution && !hasExplicitProjects) return ProjectDiscoveryResult.Empty;

        List<ArchitectureProjectDiscoveryDiagnostic> diagnostics = new();
        List<string> projectPaths = new();

        if (hasSolution) projectPaths.AddRange(ResolveSolutionProjectPaths(analysis, repositoryRoot, diagnostics));

        foreach (string explicitProject in analysis.Projects)
            projectPaths.Add(ResolvePath(explicitProject, repositoryRoot));

        return BuildDiscoveryResult(
            projectPaths, analysis, repositoryRoot, resolveAssemblyOutputs, diagnostics, cancellationToken,
            benchmarkWorkObserver, sourceTextCache);
    }

    private List<string> ResolveSolutionProjectPaths(
        ArchitectureAnalysisConfiguration analysis,
        string repositoryRoot,
        List<ArchitectureProjectDiscoveryDiagnostic> diagnostics)
    {
        string solutionPath = ResolvePath(analysis.Solution, repositoryRoot);

        if (!_fileSystem.FileExists(solutionPath))
        {
            diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                "missing solution file", analysis.Solution,
                $"Solution file '{analysis.Solution}' (resolved to '{solutionPath}') does not exist."));
            return new List<string>();
        }

        try
        {
            IReadOnlyList<string> discovered = _solutionParser.ParseProjectPaths(solutionPath, _fileSystem);
            var filtered = FilterProjects(discovered, repositoryRoot, analysis).ToList();

            if (filtered.Count == 0)
                diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                    "no C# projects discovered", analysis.Solution,
                    $"Solution file '{analysis.Solution}' was parsed successfully but no .csproj entries were discovered (after project_include/project_exclude filtering, if configured)."));

            return filtered;
        }
        catch (Exception ex)
        {
            diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                "unparsable solution file", analysis.Solution,
                $"Solution file '{analysis.Solution}' could not be parsed: {ex.Message}"));
            return new List<string>();
        }
    }

    private ProjectDiscoveryResult BuildDiscoveryResult(
        List<string> projectPaths,
        ArchitectureAnalysisConfiguration analysis,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        List<ArchitectureProjectDiscoveryDiagnostic> diagnostics,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver = null,
        ArchitectureSourceTextCache? sourceTextCache = null)
    {
        List<string> targetAssemblyNames = new();
        List<string> assemblySearchPaths = new();
        List<string> sourceRoots = new();
        List<ArchitectureDiscoveredProject> discoveredProjects = new();
        Dictionary<string, string> resolvedAssemblyPaths = new(StringComparer.Ordinal);
        Dictionary<string, string> resolvedAssemblyPathsByProject = new(StringComparer.OrdinalIgnoreCase);

        Dictionary<string, int> projectCountsByDirectory = new(ArchitectureProjectSourceInventory.DirectoryComparer);
        foreach (string projectPath in projectPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? string.Empty;
            projectCountsByDirectory[directory] = projectCountsByDirectory.GetValueOrDefault(directory) + 1;
        }

        HashSet<string> sharedDirectories = projectCountsByDirectory
            .Where(pair => pair.Value > 1)
            .Select(pair => pair.Key)
            .ToHashSet(ArchitectureProjectSourceInventory.DirectoryComparer);

        using ArchitectureProjectSourceInventory sourceInventory =
            new(_fileSystem, sourceTextCache, benchmarkWorkObserver, sharedDirectories);

        foreach (string projectPath in projectPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessProjectPath(
                projectPath, analysis, repositoryRoot, resolveAssemblyOutputs,
                diagnostics, targetAssemblyNames, assemblySearchPaths, sourceRoots, discoveredProjects,
                resolvedAssemblyPaths, resolvedAssemblyPathsByProject, benchmarkWorkObserver, sourceInventory);
        }

        return new ProjectDiscoveryResult(
            targetAssemblyNames.Distinct(StringComparer.Ordinal).ToArray(),
            assemblySearchPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            sourceRoots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            diagnostics)
        {
            DiscoveredProjects = discoveredProjects,
            ResolvedAssemblyPaths = resolvedAssemblyPaths,
            ResolvedAssemblyPathsByNormalizedProjectPath = resolvedAssemblyPathsByProject
        };
    }

    private void ProcessProjectPath( // NOSONAR: discovery accumulators remain independently owned by the caller.
        string projectPath,
        ArchitectureAnalysisConfiguration analysis,
        string repositoryRoot,
        bool resolveAssemblyOutputs,
        List<ArchitectureProjectDiscoveryDiagnostic> diagnostics,
        List<string> targetAssemblyNames,
        List<string> assemblySearchPaths,
        List<string> sourceRoots,
        List<ArchitectureDiscoveredProject> discoveredProjects,
        Dictionary<string, string> resolvedAssemblyPaths,
        Dictionary<string, string> resolvedAssemblyPathsByProject,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureProjectSourceInventory sourceInventory)
    {
        if (!_fileSystem.FileExists(projectPath))
        {
            diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                "missing project file", projectPath, $"Project file '{projectPath}' does not exist."));
            return;
        }

        DiscoveredProjectFile projectFile;
        ArchitectureProjectSourceSnapshot sources;
        try
        {
            sources = sourceInventory.BeginProject(
                Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? string.Empty);
            projectFile = _projectFileParser is ArchitectureProjectFileParser
                ? ArchitectureProjectFileParser.Parse(
                    projectPath, _fileSystem, benchmarkWorkObserver, sources)
                : _projectFileParser.Parse(projectPath, _fileSystem);
        }
        catch (Exception ex)
        {
            diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                "unparsable project file", projectPath,
                $"Project file '{projectPath}' could not be parsed: {ex.Message}"));
            return;
        }

        // A project is a valid source root as soon as it parses, regardless of whether its
        // build output can be (or needs to be) resolved for assembly seeding.
        sourceRoots.Add(GetRelativeDirectory(repositoryRoot, projectPath));
        discoveredProjects.Add(BuildDiscoveredProject(projectFile, projectPath, repositoryRoot));
        string normalizedProjectPath = ProjectPathNormalizer.Normalize(GetRelativePath(repositoryRoot, projectPath));

        if (!resolveAssemblyOutputs) return;

        if (projectFile.TargetFrameworks.Count == 0)
        {
            diagnostics.Add(new ArchitectureProjectDiscoveryDiagnostic(
                "missing target framework", projectPath,
                $"Project '{projectPath}' declares no <TargetFramework> or <TargetFrameworks>."));
            return;
        }

        if (!TryResolveOutput(projectFile, analysis, _fileSystem, sources, out string outputDirectory,
                out ArchitectureProjectDiscoveryDiagnostic? diagnostic, out string? staleArtifactPath))
        {
            diagnostics.Add(diagnostic!);

            // A stale build output is not safe to scan, but its physical path is still real evidence
            // for build-state preflight: without it, preflight cannot tell "stale" from "missing" and
            // misreports MissingArtifact. Withholding it from targetAssemblyNames/assemblySearchPaths
            // keeps ordinary scanning from consuming the stale bytes.
            if (staleArtifactPath != null)
            {
                resolvedAssemblyPaths[projectFile.AssemblyName] = staleArtifactPath;
                resolvedAssemblyPathsByProject[normalizedProjectPath] = staleArtifactPath;
            }

            return;
        }

        targetAssemblyNames.Add(projectFile.AssemblyName);
        assemblySearchPaths.Add(outputDirectory);
        string resolvedAssemblyPath = Path.Combine(outputDirectory, $"{projectFile.AssemblyName}.dll");
        resolvedAssemblyPaths[projectFile.AssemblyName] = resolvedAssemblyPath;
        resolvedAssemblyPathsByProject[normalizedProjectPath] = resolvedAssemblyPath;
    }

    private static ArchitectureDiscoveredProject BuildDiscoveredProject(
        DiscoveredProjectFile projectFile, string projectPath, string repositoryRoot)
    {
        return new ArchitectureDiscoveredProject(
            GetRelativePath(repositoryRoot, projectPath),
            projectFile.AssemblyName,
            projectFile.TargetFrameworks,
            projectFile.PackageReferences,
            projectFile.FrameworkReferences,
            projectFile.Properties.ToDictionary(
                pair => pair.Key,
                pair => pair.Value with { SourcePath = GetRelativePath(repositoryRoot, pair.Value.SourcePath) },
                StringComparer.OrdinalIgnoreCase),
            projectFile.FriendAssemblies
                .Select(entry => entry with { SourcePath = GetRelativePath(repositoryRoot, entry.SourcePath) })
                .ToList(),
            projectFile.ProjectReferences
                .Select(entry => new ArchitectureDiscoveredProjectReference(
                    GetRelativePath(repositoryRoot, entry.Path),
                    GetRelativePath(repositoryRoot, entry.SourcePath)))
                .ToList());
    }

    private static bool TryResolveOutput(
        DiscoveredProjectFile projectFile,
        ArchitectureAnalysisConfiguration analysis,
        IArchitectureFileSystem fileSystem,
        ArchitectureProjectSourceSnapshot sources,
        out string outputDirectory,
        out ArchitectureProjectDiscoveryDiagnostic? diagnostic,
        out string? staleArtifactPath)
    {
        outputDirectory = string.Empty;
        diagnostic = null;
        staleArtifactPath = null;
        string projectDirectory = Path.GetDirectoryName(projectFile.AbsolutePath) ?? string.Empty;
        string configuration = string.IsNullOrWhiteSpace(analysis.Configuration) ? "Debug" : analysis.Configuration;

        if (!string.IsNullOrWhiteSpace(analysis.TargetFramework))
        {
            string candidatePath = BuildOutputDirectory(projectDirectory, configuration, analysis.TargetFramework);
            if (!fileSystem.FileExists(Path.Combine(candidatePath, $"{projectFile.AssemblyName}.dll")))
            {
                diagnostic = new ArchitectureProjectDiscoveryDiagnostic(
                    "missing project build output", projectFile.AbsolutePath,
                    $"Project '{projectFile.AbsolutePath}' has no build output for analysis.target_framework '{analysis.TargetFramework}' (checked '{candidatePath}').");
                return false;
            }

            return FinishResolve(
                projectFile, candidatePath, fileSystem, sources, out outputDirectory,
                out diagnostic, out staleArtifactPath);
        }

        List<(string Framework, string Directory, bool HasOutput)> candidates = projectFile.TargetFrameworks
            .Select(framework =>
            {
                string directory = BuildOutputDirectory(projectDirectory, configuration, framework);
                bool hasOutput = fileSystem.FileExists(Path.Combine(directory, $"{projectFile.AssemblyName}.dll"));
                return (framework, directory, hasOutput);
            })
            .ToList();

        var withOutput =
            candidates.Where(candidate => candidate.HasOutput).ToList();

        if (withOutput.Count == 1)
            return FinishResolve(
                projectFile, withOutput[0].Directory, fileSystem, sources,
                out outputDirectory, out diagnostic, out staleArtifactPath);

        string checkedList = string.Join(", ", candidates.Select(candidate =>
            $"{candidate.Framework} ({(candidate.HasOutput ? "found" : "missing")})"));

        if (withOutput.Count == 0)
        {
            diagnostic = new ArchitectureProjectDiscoveryDiagnostic(
                "missing project build output", projectFile.AbsolutePath,
                $"Project '{projectFile.AbsolutePath}' has no build output for any candidate target framework. Checked: {checkedList}.");
            return false;
        }

        diagnostic = new ArchitectureProjectDiscoveryDiagnostic(
            "ambiguous project build output", projectFile.AbsolutePath,
            $"Project '{projectFile.AbsolutePath}' is multi-targeted and has build output for more than one target framework. Checked: {checkedList}. Set analysis.target_framework to disambiguate.");
        return false;
    }

    private static bool FinishResolve(
        DiscoveredProjectFile projectFile,
        string candidateOutputDirectory,
        IArchitectureFileSystem fileSystem,
        ArchitectureProjectSourceSnapshot sources,
        out string outputDirectory,
        out ArchitectureProjectDiscoveryDiagnostic? diagnostic,
        out string? staleArtifactPath)
    {
        outputDirectory = string.Empty;
        diagnostic = null;
        staleArtifactPath = null;
        string dllPath = Path.Combine(candidateOutputDirectory, $"{projectFile.AssemblyName}.dll");
        DateTime dllWriteTimeUtc = fileSystem.GetLastWriteTimeUtc(dllPath);
        DateTime projectFileWriteTimeUtc = fileSystem.GetLastWriteTimeUtc(projectFile.AbsolutePath);
        DateTime latestSourceWriteTimeUtc = sources.LatestSourceWriteTimeUtc is { } sourceTime && sourceTime > projectFileWriteTimeUtc
            ? sourceTime
            : projectFileWriteTimeUtc;

        if (dllWriteTimeUtc < latestSourceWriteTimeUtc)
        {
            diagnostic = new ArchitectureProjectDiscoveryDiagnostic(
                "stale project build output", projectFile.AbsolutePath,
                $"Project '{projectFile.AbsolutePath}' build output '{dllPath}' (last built {dllWriteTimeUtc:O}) is older than its sources (last changed {latestSourceWriteTimeUtc:O}). Rebuild the project before validating.");
            staleArtifactPath = dllPath;
            return false;
        }

        outputDirectory = candidateOutputDirectory;
        return true;
    }

    private static string BuildOutputDirectory(string projectDirectory, string configuration, string targetFramework)
    {
        return Path.Combine(projectDirectory, "bin", configuration, targetFramework);
    }

    private static IEnumerable<string> FilterProjects(
        IReadOnlyList<string> discoveredPaths,
        string repositoryRoot,
        ArchitectureAnalysisConfiguration analysis)
    {
        foreach (string path in discoveredPaths)
        {
            string relativePath = GetRelativePath(repositoryRoot, path);

            if (analysis.ProjectInclude.Count > 0 &&
                !analysis.ProjectInclude.Any(pattern => ProjectPathGlob.IsMatch(relativePath, pattern)))
                continue;

            if (analysis.ProjectExclude.Any(pattern => ProjectPathGlob.IsMatch(relativePath, pattern))) continue;

            yield return path;
        }
    }

    private static string ResolvePath(string rawPath, string repositoryRoot)
    {
        return Path.IsPathRooted(rawPath) ? rawPath : Path.GetFullPath(Path.Combine(repositoryRoot, rawPath));
    }

    private static string GetRelativePath(string repositoryRoot, string fullPath)
    {
        return Path.GetRelativePath(repositoryRoot, fullPath).Replace('\\', '/');
    }

    private static string GetRelativeDirectory(string repositoryRoot, string projectPath)
    {
        string directory = Path.GetDirectoryName(projectPath) ?? projectPath;
        return GetRelativePath(repositoryRoot, directory);
    }

    private static void ApplyDiscoveryResult(ArchitectureAnalysisConfiguration analysis,
        ProjectDiscoveryResult discovery)
    {
        bool seedAssemblies = analysis.TargetAssemblies.Count == 0 && discovery.TargetAssemblyNames.Count > 0;

        if (seedAssemblies)
        {
            analysis.TargetAssemblies = discovery.TargetAssemblyNames.ToList();
            analysis.AssemblySearchPaths = analysis.AssemblySearchPaths
                .Concat(discovery.AssemblySearchPaths)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (analysis.SourceRoots.Count == 0 && discovery.SourceRoots.Count > 0)
            analysis.SourceRoots = discovery.SourceRoots.ToList();
    }
}
