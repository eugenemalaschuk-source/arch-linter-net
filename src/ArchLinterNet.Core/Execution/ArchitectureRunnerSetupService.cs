using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Abstractions;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Discovery.Abstractions;
using ArchLinterNet.Core.Execution.Abstractions;
using ArchLinterNet.Core.Execution.Results;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Resolution;
using ArchLinterNet.Core.Resolution.Abstractions;

namespace ArchLinterNet.Core.Execution;

public sealed class ArchitectureRunnerSetupService(
    IArchitecturePolicyDocumentLoader policyDocumentLoader,
    IArchitectureBaselineLoadingService baselineLoadingService,
    IArchitectureRepositoryRootResolver repositoryRootResolver,
    IConditionSetResolutionService conditionSetResolutionService,
    IArchitectureProjectDiscoveryService projectDiscoveryService,
    IArchitectureAssemblyResolutionService assemblyResolutionService) : IArchitectureRunnerSetupService
{
    // Public-API workflows capture the exact project output that build-state receipts verify.
    // This internal runner mode lets their ordinary (fresh-process) reads include discovered
    // project output paths even when analysis.target_assemblies is authored explicitly.
    internal const string PublicApiResolutionMode = "public-api";

    // Internal CI fan-out mode: select and load the exact project outputs whose receipts were
    // published by the producer, without changing contract-mode selection or building anything.
    internal const string PreparedCandidateResolutionMode = "prepared-candidate";

    public ArchitectureContractDocument LoadDocument(
        string policyPath,
        string? baselinePath = null,
        ValidationTiming? timing = null)
    {
        return LoadDocument(policyPath, baselinePath, timing, default);
    }

    public ArchitectureContractDocument LoadDocument(
        string policyPath,
        string? baselinePath,
        ValidationTiming? timing,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArchitectureContractDocument document;
        using (timing?.Measure("yaml_loading", indent: 1))
            document = policyDocumentLoader.Load(policyPath, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (baselinePath != null)
        {
            using (timing?.Measure("baseline_loading", indent: 1))
                baselineLoadingService.LoadAndMerge(document, baselinePath);

            cancellationToken.ThrowIfCancellationRequested();
        }

        return document;
    }

    public ArchitectureRunnerSetup BuildRunner(
        ArchitectureContractDocument document,
        string policyPath,
        string? conditionSetName = null,
        IReadOnlyList<string>? preprocessorSymbols = null,
        HashSet<string>? selectedContractIds = null,
        bool enableUnmatchedIgnoreTracking = true,
        ValidationTiming? timing = null,
        string? mode = null,
        CancellationToken cancellationToken = default,
        int? maxParallelism = null)
    {
        return BuildRunnerCore(document, policyPath, conditionSetName, preprocessorSymbols, selectedContractIds,
            enableUnmatchedIgnoreTracking, timing, mode, loadPostBuildArtifacts: false, maxParallelism: maxParallelism,
            benchmarkWorkObserver: null, cancellationToken: cancellationToken);
    }

    internal ArchitectureRunnerSetup BuildRunnerWithBenchmarkObserver(
        ArchitectureContractDocument document,
        string policyPath,
        BenchmarkWorkObserver benchmarkWorkObserver,
        ValidationTiming? timing = null,
        string? mode = null,
        int? maxParallelism = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(benchmarkWorkObserver);
        return BuildRunnerCore(document, policyPath, conditionSetName: null, preprocessorSymbols: null,
            selectedContractIds: null, enableUnmatchedIgnoreTracking: true, timing: timing, mode: mode,
            loadPostBuildArtifacts: false, maxParallelism: maxParallelism,
            benchmarkWorkObserver: benchmarkWorkObserver, cancellationToken: cancellationToken);
    }

    public ArchitectureRunnerSetup BuildRunnerForPostBuild(
        ArchitectureContractDocument document,
        string policyPath,
        string? conditionSetName = null,
        IReadOnlyList<string>? preprocessorSymbols = null,
        HashSet<string>? selectedContractIds = null,
        bool enableUnmatchedIgnoreTracking = true,
        ValidationTiming? timing = null,
        string? mode = null,
        CancellationToken cancellationToken = default,
        int? maxParallelism = null)
    {
        return BuildRunnerCore(document, policyPath, conditionSetName, preprocessorSymbols, selectedContractIds,
            enableUnmatchedIgnoreTracking, timing, mode, loadPostBuildArtifacts: true, maxParallelism: maxParallelism,
            benchmarkWorkObserver: null, cancellationToken: cancellationToken);
    }

    public ArchitectureRunnerPreparation PrepareRunner(
        ArchitectureContractDocument document,
        string policyPath,
        string? conditionSetName = null,
        IReadOnlyList<string>? preprocessorSymbols = null,
        HashSet<string>? selectedContractIds = null,
        string? mode = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string repositoryRoot = repositoryRootResolver.ResolveFrom(policyPath);
        IReadOnlyList<string>? symbols = ResolveSymbols(document, conditionSetName, preprocessorSymbols);
        bool canRunWithoutResolvedAssemblies = CanRunWithoutResolvedAssemblies(document, mode, selectedContractIds);
        bool usesGraphDrivenAssemblySelection = document.Analysis.TargetAssemblies.Count == 0
            && !canRunWithoutResolvedAssemblies;
        // Preparation must independently select the current project's output artifacts when
        // assembly analysis is required, even if an authored target_assemblies list would let
        // ordinary execution use probing. Project-only policies deliberately retain ordinary
        // no-assembly semantics so --ensure-built does not manufacture a build graph for them.
        bool resolveAssemblyOutputs = document.Analysis.TargetAssemblies.Count > 0
            || usesGraphDrivenAssemblySelection;
        ArchitectureSourceTextCache sourceTextCache = new();
        try
        {
            ProjectDiscoveryResult discovery =
                projectDiscoveryService is ArchitectureProjectDiscoveryService discoveryService
                    ? discoveryService.ResolveAndApply(
                        document, repositoryRoot, resolveAssemblyOutputs, benchmarkWorkObserver: null,
                        sourceTextCache, cancellationToken)
                    : projectDiscoveryService.ResolveAndApply(
                        document, repositoryRoot, resolveAssemblyOutputs, cancellationToken);

            ArchitectureSourceSetExpander.BindProjectSets(document, discovery);

            IReadOnlyList<string> targetNames = document.Analysis.TargetAssemblies
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            List<string> selectedPaths = new();
            List<string> missing = new();
            foreach (string name in targetNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (discovery.ResolvedAssemblyPaths.TryGetValue(name, out string? path) && File.Exists(path))
                {
                    selectedPaths.Add(Path.GetFullPath(path));
                }
                else
                {
                    // An ambient/default-context match would require CLR loading and is not valid
                    // cache authorization evidence. Treat it as incomplete instead.
                    missing.Add(name);
                }
            }

            (IReadOnlyList<string> closure, bool closureComplete) =
                PreparedArtifactEvidence.BuildMetadataReferenceClosure(
                    selectedPaths, discovery, cancellationToken);
            IReadOnlyDictionary<string, string> capturedDigests =
                PreparedArtifactEvidence.CaptureDigests(closure, cancellationToken);
            return new ArchitectureRunnerPreparation(
                repositoryRoot, symbols, discovery, resolveAssemblyOutputs,
                closure, capturedDigests, missing, closureComplete)
            {
                GraphDrivenRootAssemblyNames = usesGraphDrivenAssemblySelection
                    ? discovery.DiscoveredProjects
                        .Select(project => project.AssemblyName)
                        .Where(static name => !string.IsNullOrWhiteSpace(name))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()
                    : Array.Empty<string>(),
                SourceLease = new ArchitectureSourceTextCacheLease(sourceTextCache),
            };
        }
        catch
        {
            sourceTextCache.Dispose();
            throw;
        }
    }

    public ArchitectureRunnerSetup MaterializePreparedRunner(
        ArchitectureContractDocument document,
        ArchitectureRunnerPreparation preparation,
        HashSet<string>? selectedContractIds = null,
        bool enableUnmatchedIgnoreTracking = true,
        ValidationTiming? timing = null,
        string? mode = null,
        CancellationToken cancellationToken = default,
        int? maxParallelism = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!preparation.HasCompleteRootSelection)
        {
            throw new InvalidOperationException("Prepared artifact selection is incomplete and cannot be materialized.");
        }

        VerifyPreparedArtifacts(preparation, cancellationToken);

        // The preparation hands over its version-validated snapshot instead of forcing analysis to
        // re-read everything. If a caller built a preparation without the internal seam, create a
        // fresh one so each materialization still has a single bounded run-scoped cache.
        ArchitectureSourceTextCache sourceTextCache =
            preparation.SourceLease?.TakeOrCreate() ?? new ArchitectureSourceTextCache();
        try
        {
            ResolutionResult resolution;
            using (timing?.Measure("assembly_resolution", indent: 1))
            {
                resolution = assemblyResolutionService.ResolvePostBuild(
                    document, preparation.RepositoryRoot, preparation.ProjectDiscovery,
                    preparation.ResolveAssemblyOutputs, mode, selectedContractIds,
                    preparation.CapturedArtifactContentDigests, cancellationToken);
            }

            ArchitectureAnalysisContext context = CreateAnalysisContext(
                preparation.RepositoryRoot, resolution, preparation.ProjectDiscovery,
                maxParallelism, timing, benchmarkWorkObserver: null, sourceTextCache,
                cancellationToken: cancellationToken);
            ArchitectureContractRunner runner = CreateRunner(
                context, document, selectedContractIds, enableUnmatchedIgnoreTracking, preparation.PreprocessorSymbols);
            return new ArchitectureRunnerSetup(preparation.RepositoryRoot, runner)
            {
                AssemblyLoads = resolution.AssemblyLoads
            };
        }
        catch
        {
            sourceTextCache.Dispose();
            throw;
        }
    }

    private ArchitectureRunnerSetup BuildRunnerCore(
        ArchitectureContractDocument document,
        string policyPath,
        string? conditionSetName,
        IReadOnlyList<string>? preprocessorSymbols,
        HashSet<string>? selectedContractIds,
        bool enableUnmatchedIgnoreTracking,
        ValidationTiming? timing,
        string? mode,
        bool loadPostBuildArtifacts,
        int? maxParallelism,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string repositoryRoot;
        using (timing?.Measure("root_resolution", indent: 1))
            repositoryRoot = repositoryRootResolver.ResolveFrom(policyPath);

        IReadOnlyList<string>? symbols;
        using (timing?.Measure("condition_set_resolution", indent: 1))
            symbols = ResolveSymbols(document, conditionSetName, preprocessorSymbols);

        cancellationToken.ThrowIfCancellationRequested();

        ArchitectureSourceTextCache sourceTextCache = new();
        try
        {
            using (timing?.Measure("assembly_resolution", indent: 1))
            {
                bool resolveAssemblyOutputs = string.Equals(mode, PublicApiResolutionMode, StringComparison.Ordinal)
                    || string.Equals(mode, PreparedCandidateResolutionMode, StringComparison.Ordinal)
                    || ShouldResolveAssemblyOutputs(document, mode, selectedContractIds);
                if (loadPostBuildArtifacts)
                {
                    // Explicit target_assemblies normally keep discovery from probing project output.
                    // After ensure-built, however, the freshly built project outputs are authoritative
                    // for this snapshot and must be available to the isolated resolver below.
                    resolveAssemblyOutputs = true;
                }

                ProjectDiscoveryResult discovery =
                    projectDiscoveryService is ArchitectureProjectDiscoveryService discoveryService
                        ? discoveryService.ResolveAndApply(document, repositoryRoot, resolveAssemblyOutputs,
                            benchmarkWorkObserver, sourceTextCache, cancellationToken)
                        : projectDiscoveryService.ResolveAndApply(
                            document, repositoryRoot, resolveAssemblyOutputs, cancellationToken);
                ArchitectureSourceSetExpander.BindProjectSets(document, discovery);

                cancellationToken.ThrowIfCancellationRequested();

                ResolutionResult resolution = loadPostBuildArtifacts
                    ? assemblyResolutionService.ResolvePostBuild(
                        document, repositoryRoot, discovery, resolveAssemblyOutputs, mode, selectedContractIds,
                        cancellationToken: cancellationToken)
                    : assemblyResolutionService.Resolve(
                        document, repositoryRoot, discovery, resolveAssemblyOutputs, mode, selectedContractIds,
                        cancellationToken);

                ArchitectureAnalysisContext context = CreateAnalysisContext(
                    repositoryRoot, resolution, discovery, maxParallelism, timing, benchmarkWorkObserver,
                    sourceTextCache, cancellationToken);
                ArchitectureContractRunner runner = CreateRunner(
                    context, document, selectedContractIds, enableUnmatchedIgnoreTracking, symbols);

                return new ArchitectureRunnerSetup(repositoryRoot, runner)
                {
                    AssemblyLoads = resolution.AssemblyLoads
                };
            }
        }
        catch
        {
            sourceTextCache.Dispose();
            throw;
        }
    }

    private IReadOnlyList<string> ResolveSymbols(
        ArchitectureContractDocument document, string? conditionSetName, IReadOnlyList<string>? preprocessorSymbols)
    {
        if (preprocessorSymbols != null)
        {
            return preprocessorSymbols;
        }

        if (!conditionSetResolutionService.TryResolve(document, conditionSetName, out IReadOnlyList<string>? symbols,
                out string? resolveError))
        {
            throw new InvalidOperationException(resolveError);
        }

        return symbols;
    }

    private static void VerifyPreparedArtifacts(
        ArchitectureRunnerPreparation preparation,
        CancellationToken cancellationToken)
    {
        foreach ((string path, string preparedDigest) in preparation.CapturedArtifactContentDigests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string currentDigest = File.Exists(path)
                ? BuildStateCanonicalHasher.ComputeContentDigest(path, cancellationToken)
                : "missing";
            if (!string.Equals(preparedDigest, currentDigest, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Prepared artifact '{path}' changed after cache authorization; reprepare is required.");
            }
        }
    }

    private static bool ShouldResolveAssemblyOutputs(
        ArchitectureContractDocument document,
        string? mode,
        HashSet<string>? selectedContractIds)
    {
        if (ArchitectureMetricProjectOwnership.RequiresExactArtifactBinding(document))
        {
            // Explicit target_assemblies still need read-only project-output evidence before a
            // metric can turn a resolved assembly artifact into a trusted project contributor.
            // This does not prepare a build; it only reuses the normal discovery inspection.
            return true;
        }

        if (document.Analysis.TargetAssemblies.Count > 0)
        {
            return false;
        }

        return !CanRunWithoutResolvedAssemblies(document, mode, selectedContractIds);
    }

    private static bool CanRunWithoutResolvedAssemblies(
        ArchitectureContractDocument document,
        string? mode,
        HashSet<string>? selectedContractIds)
    {
        ArchitectureContractCatalog catalog = ArchitectureContractCatalog.Build(document);
        IEnumerable<IArchitectureContract> relevantContracts = mode != null
            ? catalog.ContractsFor(mode)
            : catalog.ContractsFor("strict").Concat(catalog.ContractsFor("audit"));

        List<IArchitectureContract> selectedContracts = relevantContracts
            .Where(contract => selectedContractIds == null || selectedContractIds.Count == 0
                || (contract.Id != null && selectedContractIds.Contains(contract.Id)))
            .ToList();

        return selectedContracts.Count > 0
            && selectedContracts.All(static contract => contract is ArchitectureProjectMetadataContract
                || contract is ArchitectureCoverageContract { Scope: "project" });
    }

    private static ArchitectureAnalysisContext CreateAnalysisContext(
        string repositoryRoot,
        ResolutionResult resolution,
        ProjectDiscoveryResult discovery,
        int? maxParallelism,
        ValidationTiming? timing,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureSourceTextCache sourceTextCache,
        CancellationToken cancellationToken)
    {
        ProjectDiscoveryResult? attemptedDiscovery = ReferenceEquals(discovery, ProjectDiscoveryResult.Empty)
            ? null
            : discovery;
        ArchitectureAnalysisContext context = new(repositoryRoot, resolution.ResolvedAssemblies,
            resolution.MissingAssemblyNames, resolution.AssemblyProbingPaths, discovery.Diagnostics, attemptedDiscovery,
            resolution.IsolatedLoadScope, resolution.SelectedAssemblyArtifactPaths)
        {
            ResolvedAssemblyArtifactPaths = resolution.ResolvedAssemblyArtifactPaths,
            CancellationToken = cancellationToken,
            MaxParallelism = MaxParallelismResolver.Resolve(maxParallelism),
            Timing = timing,
            BenchmarkWorkObserver = benchmarkWorkObserver,
            SourceTextCache = sourceTextCache,
        };
        context.RegisterRunScopedResource(sourceTextCache);
        return context;
    }

    private static ArchitectureContractRunner CreateRunner(
        ArchitectureAnalysisContext context,
        ArchitectureContractDocument document,
        HashSet<string>? selectedContractIds,
        bool enableUnmatchedIgnoreTracking,
        IReadOnlyList<string>? preprocessorSymbols)
    {
        return new ArchitectureContractRunner(context, document, selectedContractIds,
            enableUnmatchedIgnoreTracking, preprocessorSymbols: preprocessorSymbols);
    }
}
