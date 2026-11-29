using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Resolution;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace ArchLinterNet.Core.Scanning;

internal sealed class ArchitectureSourceScanner : IArchitectureSourceScanner
{
    private static readonly string[] _defaultSourceRoots = ["src", "tests"];

    public IEnumerable<ArchitectureViolation> FindMethodBodyViolations(
        string repositoryRoot,
        string sourceNamespacePrefix,
        IReadOnlyList<string> forbiddenCallPatterns,
        ArchitectureContractExecutionContext executionContext,
        string[]? sourceRoots = null,
        ArchitectureLayer? sourceLayer = null,
        IReadOnlyList<string>? preprocessorSymbols = null,
        IArchitectureFileSystem? fileSystem = null,
        IRoslynCompilationFactory? compilationFactory = null,
        IArchitectureAssemblyLoader? assemblyLoader = null,
        IReadOnlyList<string>? explicitReferenceAssemblyPaths = null,
        string? sourceAssemblyHint = null,
        CancellationToken cancellationToken = default)
    {
        return FindMethodBodyViolationsWithObserver(new ArchitectureMethodBodyScanRequest
        {
            RepositoryRoot = repositoryRoot,
            SourceNamespacePrefix = sourceNamespacePrefix,
            ForbiddenCallPatterns = forbiddenCallPatterns,
            ExecutionContext = executionContext,
            SourceRoots = sourceRoots,
            SourceLayer = sourceLayer,
            PreprocessorSymbols = preprocessorSymbols,
            FileSystem = fileSystem,
            CompilationFactory = compilationFactory,
            AssemblyLoader = assemblyLoader,
            ExplicitReferenceAssemblyPaths = explicitReferenceAssemblyPaths,
            SourceAssemblyHint = sourceAssemblyHint,
            CancellationToken = cancellationToken
        });
    }

    public IReadOnlyList<string> FindMatchingSourceFiles(
        string repositoryRoot,
        ArchitectureLayer layer,
        string[]? sourceRoots = null,
        IArchitectureFileSystem? fileSystem = null)
    {
        return FindMatchingSourceFiles(repositoryRoot, layer, sourceRoots, fileSystem, CancellationToken.None);
    }

    internal static IEnumerable<ArchitectureViolation> FindMethodBodyViolationsWithObserver(
        ArchitectureMethodBodyScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string repositoryRoot = request.RepositoryRoot;
        string sourceNamespacePrefix = request.SourceNamespacePrefix;
        IReadOnlyList<string> forbiddenCallPatterns = request.ForbiddenCallPatterns;
        ArchitectureContractExecutionContext executionContext = request.ExecutionContext;
        string[]? sourceRoots = request.SourceRoots;
        ArchitectureLayer? sourceLayer = request.SourceLayer;
        IReadOnlyList<string>? preprocessorSymbols = request.PreprocessorSymbols;
        IArchitectureFileSystem? fileSystem = request.FileSystem;
        IRoslynCompilationFactory? compilationFactory = request.CompilationFactory;
        IArchitectureAssemblyLoader? assemblyLoader = request.AssemblyLoader;
        IReadOnlyList<string>? explicitReferenceAssemblyPaths = request.ExplicitReferenceAssemblyPaths;
        string? sourceAssemblyHint = request.SourceAssemblyHint;
        CancellationToken cancellationToken = request.CancellationToken;
        BenchmarkWorkObserver? benchmarkWorkObserver = request.BenchmarkWorkObserver;
        fileSystem ??= ArchitectureFileSystem.Real;
        compilationFactory ??= RoslynCompilationFactory.Real;
        assemblyLoader ??= ArchitectureAssemblyLoader.Real;

        ArchitectureLayer effectiveLayer = sourceLayer
                                           ?? new ArchitectureLayer { Namespace = sourceNamespacePrefix };
        IReadOnlyList<string> sourceFiles = request.PreparedSourceFilePaths
            ?? FindMatchingSourceFiles(repositoryRoot, effectiveLayer, sourceRoots, fileSystem, cancellationToken)
                .ToList();
        if (sourceFiles.Count == 0) return Array.Empty<ArchitectureViolation>();

        CSharpCompilation compilation;
        if (request.PreparedCompilation is { } preparedCompilation)
        {
            compilation = preparedCompilation;
        }
        else
        {
            // The compilation build itself (parsing every source file, resolving references) is not
            // individually interruptible — it is one call into the Roslyn API — but is checked
            // immediately before and after so it does not run unconditionally on an already-cancelled
            // token, and per-file semantic analysis below is checked at each syntax tree boundary.
            cancellationToken.ThrowIfCancellationRequested();
            if (benchmarkWorkObserver is not null)
            {
                for (int index = 0; index < sourceFiles.Count; index++)
                {
                    benchmarkWorkObserver.RecordMethodBodySyntaxTreeParse();
                }
            }
            compilation = compilationFactory.Create(
                "ArchitectureSourceScanner", sourceFiles, preprocessorSymbols, fileSystem, assemblyLoader,
                explicitReferenceAssemblyPaths);
            benchmarkWorkObserver?.RecordMethodBodyCompilation(compilation.SyntaxTrees.Length);
            cancellationToken.ThrowIfCancellationRequested();
        }
        IReadOnlyList<ForbiddenCallPattern> patterns =
            ArchitectureForbiddenCallMatcher.NormalizePatterns(forbiddenCallPatterns);
        Dictionary<string, bool> matchCache = new(StringComparer.Ordinal);
        List<ArchitectureViolation> violations = new();

        foreach (SyntaxTree syntaxTree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SemanticModel semanticModel = compilation.GetSemanticModel(syntaxTree, true);
            CompilationUnitSyntax root = syntaxTree.GetCompilationUnitRoot(cancellationToken);

            if (!ContainsNamespace(root, effectiveLayer)) continue;

            List<ForbiddenCallMatch> matches = FindForbiddenUsagesInBodies(
                semanticModel, root, patterns, matchCache,
                onSemanticLookup: benchmarkWorkObserver is null
                    ? null
                    : benchmarkWorkObserver.RecordAstSemanticLookup);
            if (matches.Count == 0) continue;

            string relativePath = GetRelativePath(repositoryRoot, syntaxTree.FilePath);

            string[] unignored = matches
                .Where(match => !executionContext.IsIgnored(
                    relativePath, match.Display,
                    sourceAssemblyHint,
                    match.TargetAssembly,
                    match.TargetType,
                    match.SourceMember,
                    match.TargetMember))
                .Select(match => match.Display)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(match => match, StringComparer.Ordinal)
                .ToArray();

            if (unignored.Length == 0) continue;

            violations.Add(new ArchitectureViolation(
                executionContext.ContractName,
                executionContext.ContractId,
                relativePath,
                "method-body",
                unignored));
        }

        return violations;
    }

    private static IReadOnlyList<string> FindMatchingSourceFiles(
        string repositoryRoot,
        ArchitectureLayer layer,
        string[]? sourceRoots,
        IArchitectureFileSystem? fileSystem,
        CancellationToken cancellationToken)
    {
        fileSystem ??= ArchitectureFileSystem.Real;
        string[] roots = sourceRoots ?? _defaultSourceRoots;
        return FindSourceFilesForNamespace(repositoryRoot, layer, roots, fileSystem, cancellationToken);
    }

    internal static IReadOnlyList<ArchitectureMethodBodySourceFile> FindMatchingSourceFileInputs(
        string repositoryRoot,
        ArchitectureLayer layer,
        string[]? sourceRoots,
        IArchitectureFileSystem? fileSystem,
        CancellationToken cancellationToken,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureSourceTextCache? sourceTextCache = null)
    {
        fileSystem ??= ArchitectureFileSystem.Real;
        string[] roots = sourceRoots ?? _defaultSourceRoots;
        List<ArchitectureMethodBodySourceFile> result = new();

        foreach (string root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fullRoot = Path.Combine(repositoryRoot, root);
            if (!fileSystem.DirectoryExists(fullRoot)) continue;

            benchmarkWorkObserver?.RecordMethodBodySourceDirectoryEnumerated();
            foreach (string filePath in fileSystem.EnumerateFiles(fullRoot, "*.cs", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                benchmarkWorkObserver?.RecordMethodBodySourceFileEnumerated();

                string relativeToRoot = Path.GetRelativePath(fullRoot, filePath);
                if (ArchitectureGeneratedFileFilter.IsExcluded(relativeToRoot)) continue;

                string sourceText;
                if (sourceTextCache is not null && ReferenceEquals(sourceTextCache.FileSystem, fileSystem))
                {
                    try
                    {
                        sourceText = sourceTextCache.GetOrRead(
                            filePath,
                            benchmarkWorkObserver,
                            () => benchmarkWorkObserver?.RecordMethodBodySourceFileRead());
                    }
                    catch (IOException)
                    {
                        continue;
                    }

                    // The shared-text path reads once and checks the namespace from the same
                    // snapshot. Without a run-scoped cache the historical two-read contract is
                    // preserved so unreadable-input behavior stays identical.
                    if (!TextContainsNamespace(sourceText, layer)) continue;
                }
                else
                {
                    benchmarkWorkObserver?.RecordMethodBodySourceFileRead();
                    if (!FileContainsNamespace(filePath, layer, fileSystem)) continue;

                    benchmarkWorkObserver?.RecordMethodBodySourceFileRead();
                    sourceText = fileSystem.ReadAllText(filePath);
                }

                result.Add(new ArchitectureMethodBodySourceFile(
                    filePath,
                    SourceText.From(sourceText, checksumAlgorithm: SourceHashAlgorithm.Sha256)));
            }
        }

        return result;
    }

    private static bool TextContainsNamespace(string sourceText, ArchitectureLayer layer)
    {
        int index = 0;
        while (index < sourceText.Length)
        {
            int lineEnd = sourceText.IndexOf('\n', index);
            if (lineEnd < 0) lineEnd = sourceText.Length;

            ReadOnlySpan<char> line = sourceText.AsSpan(index, lineEnd - index).Trim();
            index = lineEnd + 1;
            if (!line.StartsWith("namespace ", StringComparison.Ordinal)) continue;

            ReadOnlySpan<char> remainder = line[10..].TrimStart();
            int terminator = 0;
            while (terminator < remainder.Length
                   && !char.IsWhiteSpace(remainder[terminator])
                   && remainder[terminator] != '{'
                   && remainder[terminator] != ';')
            {
                terminator++;
            }

            ReadOnlySpan<char> declared = remainder[..terminator];
            if (ArchitectureLayerResolver.MatchesNamespace(layer, declared.ToString())) return true;
        }

        return false;
    }

    internal static List<ForbiddenCallMatch> FindForbiddenUsagesInBodies(
        SemanticModel semanticModel,
        CompilationUnitSyntax root,
        IReadOnlyList<ForbiddenCallPattern> patterns,
        Dictionary<string, bool> matchCache,
        Action? onSyntaxNodeVisited = null,
        Action? onSemanticLookup = null)
    {
        ArchitectureSourceExecutableBodyTraversal traversal = new(
            semanticModel, patterns, matchCache, onSyntaxNodeVisited, onSemanticLookup);
        traversal.Visit(root);
        return traversal.CollectMatches();
    }

    internal static bool TryGetReferencedSymbol(
        SemanticModel semanticModel,
        SyntaxNode node,
        out ISymbol? symbol,
        out bool usedCandidateFallback,
        Action? onSemanticLookup = null)
    {
        switch (node)
        {
            case InvocationExpressionSyntax invocation:
                onSemanticLookup?.Invoke();
                symbol = GetResolvedSymbol(semanticModel.GetSymbolInfo(invocation), out usedCandidateFallback);
                break;
            case MemberAccessExpressionSyntax memberAccess:
                onSemanticLookup?.Invoke();
                symbol = GetResolvedSymbol(semanticModel.GetSymbolInfo(memberAccess), out usedCandidateFallback);
                break;
            case ObjectCreationExpressionSyntax objectCreation:
                onSemanticLookup?.Invoke();
                symbol = GetResolvedSymbol(semanticModel.GetSymbolInfo(objectCreation), out usedCandidateFallback);
                break;
            case ImplicitObjectCreationExpressionSyntax implicitObjectCreation:
                onSemanticLookup?.Invoke();
                symbol = GetResolvedSymbol(semanticModel.GetSymbolInfo(implicitObjectCreation),
                    out usedCandidateFallback);
                break;
            case IdentifierNameSyntax identifierName:
                onSemanticLookup?.Invoke();
                symbol = GetResolvedSymbol(semanticModel.GetSymbolInfo(identifierName), out usedCandidateFallback);
                break;
            default:
                symbol = null;
                usedCandidateFallback = false;
                return false;
        }

        return symbol != null;
    }

    private static ISymbol? GetResolvedSymbol(SymbolInfo symbolInfo, out bool usedCandidateFallback)
    {
        usedCandidateFallback = false;

        if (symbolInfo.Symbol != null) return symbolInfo.Symbol;

        if (symbolInfo.CandidateSymbols.Length > 0)
        {
            usedCandidateFallback = true;
            return symbolInfo.CandidateSymbols[0];
        }

        return null;
    }

    private static List<string> FindSourceFilesForNamespace(
        string repositoryRoot, ArchitectureLayer layer, string[] sourceRoots, IArchitectureFileSystem fileSystem,
        CancellationToken cancellationToken = default)
    {
        List<string> result = new();

        foreach (string root in sourceRoots)
        {
            string fullRoot = Path.Combine(repositoryRoot, root);

            if (!fileSystem.DirectoryExists(fullRoot)) continue;

            // Checked per file — a large source tree's file enumeration/read-per-line namespace
            // check is real work, not just the compilation/semantic-analysis pass afterward.
            foreach (string filePath in fileSystem.EnumerateFiles(fullRoot, "*.cs", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Checked relative to the scanned root (not the absolute path) so an ancestor
                // directory name outside the repository — e.g. the OS temp directory a test
                // fixture or CI checkout happens to live under — can never be mistaken for a
                // generated/build-output segment inside the repository itself.
                string relativeToRoot = Path.GetRelativePath(fullRoot, filePath);
                if (!ArchitectureGeneratedFileFilter.IsExcluded(relativeToRoot) &&
                    FileContainsNamespace(filePath, layer, fileSystem)) result.Add(filePath);
            }
        }

        return result;
    }

    private static bool FileContainsNamespace(string filePath, ArchitectureLayer layer,
        IArchitectureFileSystem fileSystem)
    {
        try
        {
            foreach (string line in fileSystem.ReadLines(filePath))
            {
                string trimmed = line.Trim();

                if (!trimmed.StartsWith("namespace ", StringComparison.Ordinal)) continue;

                string declared = trimmed[10..].TrimEnd('{', ' ', '\t', ';');
                if (ArchitectureLayerResolver.MatchesNamespace(layer, declared)) return true;
            }
        }
        catch (IOException)
        {
            return false;
        }

        return false;
    }

    private static bool ContainsNamespace(CompilationUnitSyntax root, ArchitectureLayer layer)
    {
        IEnumerable<string> namespaces = root.DescendantNodes()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Select(ns => ns.Name.ToString());

        return namespaces.Any(ns => ArchitectureLayerResolver.MatchesNamespace(layer, ns));
    }

    private static string GetRelativePath(string root, string fullPath)
    {
        try
        {
            return Path.GetRelativePath(root, fullPath).Replace('\\', '/');
        }
        catch (Exception)
        {
            return fullPath;
        }
    }

    /// <summary>
    ///     One forbidden-call match: <see cref="Display" /> is the human-readable, line-numbered text
    ///     used for violation reporting (never for baseline identity); <see cref="TargetAssembly" />,
    ///     <see cref="TargetMember" />, and <see cref="SourceMember" /> are the structured identity fields
    ///     derived from the resolved symbol and its enclosing member.
    /// </summary>
    internal sealed record ForbiddenCallMatch(
        string Display,
        string? TargetAssembly,
        string? TargetType,
        string TargetMember,
        string? SourceMember);
}
