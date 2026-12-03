using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.Profiling;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
public sealed class ArchitectureSourcePathOwnershipIndexTests
{
    [Test]
    public void Resolve_ExactFileOwnershipOverridesDirectoryOwnership()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src/App", "DirectoryAssembly"),
            ("src/App/Owned.cs", "ExactAssembly")
        ]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.EqualTo("ExactAssembly"));
    }

    [TestCase("SameAssembly", "SameAssembly")]
    [TestCase("FirstAssembly", "SecondAssembly")]
    public void Resolve_DuplicateExactFileEntriesAreAmbiguousEvenWhenOwnersMatch(
        string firstOwner,
        string secondOwner)
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src/App/Owned.cs", firstOwner),
            ("src/App/Owned.cs", secondOwner)
        ]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.Null);
    }

    [Test]
    public void Resolve_UsesNearestSegmentBoundaryAncestor()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src", "BroadAssembly"),
            ("src/App", "AppAssembly")
        ]);

        string? actual = index.Resolve("src/App/Features/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.EqualTo("AppAssembly"));
    }

    [Test]
    public void Resolve_DoesNotMatchAnAncestorAtAPathSegmentPrefix()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex([("src/App", "AppAssembly")]);

        string? actual = index.Resolve("src/App2/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.Null);
    }

    [Test]
    public void Resolve_RootOwnershipAppliesWhenNoMoreSpecificAncestorExists()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex([(".", "RootAssembly")]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.EqualTo("RootAssembly"));
    }

    [Test]
    public void Resolve_AncestorDuplicatesResolveWhenTheyHaveOneDistinctOwner()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src/App", "AppAssembly"),
            ("src/App", "AppAssembly"),
            ("src", "BroadAssembly")
        ]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.EqualTo("AppAssembly"));
    }

    [Test]
    public void Resolve_AmbiguousNearestAncestorDoesNotFallBackToBroaderOwner()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src", "BroadAssembly"),
            ("src/App", "FirstAssembly"),
            ("src/App", "SecondAssembly")
        ]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.Null);
    }

    [Test]
    public void Resolve_UsesOrdinalPathAndAssemblyNameComparison()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src/App", "appassembly"),
            ("src/Case/Owned.cs", "ExactAssembly")
        ]);
        Dictionary<string, string?> cache = new(StringComparer.Ordinal);

        string? pathCaseMismatch = index.Resolve("src/app/Owned.cs", cache);
        string? exactCaseMatch = index.Resolve("src/Case/Owned.cs", cache);

        Assert.Multiple(() =>
        {
            Assert.That(pathCaseMismatch, Is.Null);
            Assert.That(exactCaseMatch, Is.EqualTo("ExactAssembly"));
        });
    }

    [Test]
    public void Resolve_MatchesBaselineResolverAcrossOwnershipCases()
    {
        OwnershipCase[] cases =
        [
            new("src/App/Owned.cs", [("src/App/Owned.cs", "ExactAssembly")]),
            new("src/App/Owned.cs", [("src/App/Owned.cs", "ExactAssembly"), ("src/App/Owned.cs", "ExactAssembly")]),
            new("src/App/Owned.cs", [("src/App", "AppAssembly"), ("src/App", "AppAssembly")]),
            new("src/App/Owned.cs", [("src", "BroadAssembly"), ("src/App", "AppAssembly")]),
            new("src/App/Owned.cs", [("src", "FirstAssembly"), ("src/App", "AppAssembly"), ("src/App", "OtherAssembly")]),
            new("a/Example.cs", [(".", "RootAssembly"), ("a", "NestedAssembly")]),
            new("a/Example.cs", [(".", "SharedAssembly"), ("a", "SharedAssembly")]),
            new("a/Example.cs", [(".", "RootAssembly")]),
            new("src2/App/Owned.cs", [("src", "BroadAssembly")]),
        ];

        foreach (OwnershipCase testCase in cases)
        {
            ArchitectureSourcePathOwnershipIndex index = CreateIndex(testCase.OwnershipEntries);
            string? actual = index.Resolve(
                testCase.FilePath,
                new Dictionary<string, string?>(StringComparer.Ordinal));

            Assert.That(
                actual,
                Is.EqualTo(ResolveBaseline(testCase.FilePath, testCase.OwnershipEntries)),
                testCase.FilePath);
        }
    }

    [Test]
    public void RunSourceScan_ProjectDiscoveryRootAndOneCharacterNestedProjectRemainAmbiguous()
    {
        const string RepositoryRoot = "/fake/repo";
        string rootFile = Path.Combine(RepositoryRoot, ".", "Root.cs");
        string nestedFile = Path.Combine(RepositoryRoot, ".", "a", "Example.cs");
        string rootAssembly = typeof(ArchitectureSourceFileFactTraversal).Assembly.GetName().Name!;
        string nestedAssembly = typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly.GetName().Name!;
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(RepositoryRoot);
        fileSystem.AddDirectory(Path.Combine(RepositoryRoot, "."));
        fileSystem.AddDirectory(Path.Combine(RepositoryRoot, ".", "a"));
        fileSystem.AddFile(rootFile, "namespace Synthetic; public sealed class Root { }", DateTime.UnixEpoch);
        fileSystem.AddFile(nestedFile, "namespace Synthetic; public sealed class Example { }", DateTime.UnixEpoch);
        ProjectDiscoveryResult discovery = new(
            [rootAssembly, nestedAssembly],
            [],
            ["."],
            [])
        {
            DiscoveredProjects =
            [
                new ArchitectureDiscoveredProject("Root.csproj", rootAssembly, []),
                new ArchitectureDiscoveredProject("a/Nested.csproj", nestedAssembly, []),
            ],
        };

        ArchitectureSourceFileFactTraversal traversal = new(
            [typeof(ArchitectureSourceFileFactTraversal).Assembly, typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly],
            RepositoryRoot,
            ["."],
            preprocessorSymbols: null,
            fileSystem,
            new ArchitectureSourceFileFactIndex.ProjectOwnership(discovery, SourceRootAssemblyOwnership: null),
            new ArchitectureSourceFileFactIndex.ConstructionOptions(
                ProfilingCounters: null,
                CancellationToken.None,
                MaxParallelism: 1));

        ArchitectureSourceFileFactTraversal.SourceScanResult result = traversal.RunSourceScan();
        string[] attributedAssemblies = result.SourceMap.Keys
            .Select(key => key.AssemblyName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(result.SourceFileLineCounts.Keys, Is.EquivalentTo(["Root.cs", "a/Example.cs"]));
            Assert.That(attributedAssemblies, Is.EquivalentTo([rootAssembly]));
            Assert.That(result.SourceMap.Values.SelectMany(values => values).Select(value => value.FilePath),
                Is.EquivalentTo(["Root.cs"]));
        });
    }

    [Test]
    public void RunSourceScan_ExplicitOwnershipRetainsTrailingSpaceAfterSingleNormalization()
    {
        const string RepositoryRoot = "/fake/repo";
        string sourceRoot = Path.Combine(RepositoryRoot, "src");
        string sourceFile = Path.Combine(sourceRoot, "App ", "Owned.cs");
        string assemblyName = typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly.GetName().Name!;
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(sourceRoot);
        fileSystem.AddFile(sourceFile, "namespace Synthetic; public sealed class Owned { }", DateTime.UnixEpoch);

        ArchitectureSourceFileFactTraversal traversal = new(
            [typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly],
            RepositoryRoot,
            ["src"],
            preprocessorSymbols: null,
            fileSystem,
            new ArchitectureSourceFileFactIndex.ProjectOwnership(
                ProjectDiscovery: null,
                SourceRootAssemblyOwnership: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["src/App /"] = assemblyName,
                }),
            new ArchitectureSourceFileFactIndex.ConstructionOptions(
                ProfilingCounters: null,
                CancellationToken.None,
                MaxParallelism: 1));

        ArchitectureSourceFileFactTraversal.SourceScanResult result = traversal.RunSourceScan();

        Assert.That(result.SourceMap.Keys.Select(key => key.AssemblyName), Is.EquivalentTo([assemblyName]));
        Assert.That(result.SourceMap.Values.SelectMany(values => values).Single().FilePath, Is.EqualTo("src/App /Owned.cs"));
    }

    [Test]
    public void RunSourceScan_DiscoveredProjectDirectoryWithTrailingSpaceMatchesBaselineNormalization()
    {
        const string RepositoryRoot = "/fake/repo";
        string sourceRoot = Path.Combine(RepositoryRoot, "src");
        string sourceFile = Path.Combine(sourceRoot, "App ", "Owned.cs");
        string assemblyName = typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly.GetName().Name!;
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(sourceRoot);
        fileSystem.AddFile(sourceFile, "namespace Synthetic; public sealed class Owned { }", DateTime.UnixEpoch);
        ProjectDiscoveryResult discovery = new([assemblyName], [], ["src"], [])
        {
            DiscoveredProjects =
            [
                new ArchitectureDiscoveredProject("src/App /Project.csproj", assemblyName, []),
            ],
        };

        ArchitectureSourceFileFactTraversal traversal = new(
            [typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly],
            RepositoryRoot,
            ["src"],
            preprocessorSymbols: null,
            fileSystem,
            new ArchitectureSourceFileFactIndex.ProjectOwnership(discovery, SourceRootAssemblyOwnership: null),
            new ArchitectureSourceFileFactIndex.ConstructionOptions(
                ProfilingCounters: null,
                CancellationToken.None,
                MaxParallelism: 1));

        ArchitectureSourceFileFactTraversal.SourceScanResult result = traversal.RunSourceScan();
        const string NormalizedSourceFile = "src/App /Owned.cs";
        string? baselineOwner = ResolveBaseline(NormalizedSourceFile, [("src/App", assemblyName)]);

        Assert.Multiple(() =>
        {
            Assert.That(baselineOwner, Is.Null);
            Assert.That(result.SourceFileLineCounts.Keys, Is.EquivalentTo([NormalizedSourceFile]));
            Assert.That(result.SourceMap, Is.Empty);
        });
    }

    [Test]
    public void Resolve_AncestorAssemblyNamesAreComparedWithOrdinalCaseSensitivity()
    {
        ArchitectureSourcePathOwnershipIndex index = CreateIndex(
        [
            ("src/App", "Assembly"),
            ("src/App", "assembly")
        ]);

        string? actual = index.Resolve("src/App/Owned.cs", new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.That(actual, Is.Null);
    }

    [Test]
    public void Resolve_CachesAnAmbiguousDirectoryAsUnknown()
    {
        BenchmarkWorkObserver observer = new();
        ArchitectureSourcePathOwnershipIndex index = new(
        [
            ("src/App", "FirstAssembly"),
            ("src/App", "SecondAssembly")
        ],
        observer);
        Dictionary<string, string?> cache = new(StringComparer.Ordinal);

        string? first = index.Resolve("src/App/First.cs", cache);
        string? second = index.Resolve("src/App/Second.cs", cache);
        bool unknownValueCached = cache.TryGetValue("src/App", out string? cachedOwner);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Null);
            Assert.That(second, Is.Null);
            Assert.That(unknownValueCached, Is.True);
            Assert.That(cachedOwner, Is.Null);
            Assert.That(observer.SourceOwnershipDirectoryCacheHits, Is.EqualTo(1));
            Assert.That(observer.SourceOwnershipAncestorPathProbes, Is.EqualTo(1));
        });
    }

    [Test]
    public void Resolve_ExactProbePrecedesDirectoryCacheAndCacheIsBoundedByOwnerEntries()
    {
        BenchmarkWorkObserver observer = new();
        ArchitectureSourcePathOwnershipIndex index = new(
        [
            ("src/App", "DirectoryAssembly"),
            ("src/App/Second.cs", "ExactAssembly")
        ],
        observer);
        Dictionary<string, string?> cache = new(StringComparer.Ordinal);

        string? first = index.Resolve("src/App/First.cs", cache);
        string? exact = index.Resolve("src/App/Second.cs", cache);
        string? cached = index.Resolve("src/App/Third.cs", cache);
        for (int fileIndex = 0; fileIndex < 5; fileIndex++)
        {
            index.Resolve($"src/App/Feature{fileIndex}/Owned.cs", cache);
        }

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo("DirectoryAssembly"));
            Assert.That(exact, Is.EqualTo("ExactAssembly"));
            Assert.That(cached, Is.EqualTo("DirectoryAssembly"));
            Assert.That(observer.SourceOwnershipExactPathProbes, Is.EqualTo(8));
            Assert.That(observer.SourceOwnershipDirectoryCacheHits, Is.EqualTo(1));
            Assert.That(observer.SourceOwnershipDirectoryCacheMisses, Is.EqualTo(6));
            Assert.That(observer.SourceOwnershipDirectoryCacheStores, Is.EqualTo(2));
            Assert.That(cache.Count, Is.EqualTo(2));
            Assert.That(cache.Count, Is.LessThanOrEqualTo(observer.SourceOwnershipIndexEntries));
        });
    }

    [Test]
    public void RunSourceScan_ExcludesGeneratedFilesBeforeOwnershipResolution()
    {
        const string RepositoryRoot = "/fake/repo";
        string sourceRoot = Path.Combine(RepositoryRoot, "src");
        string sourceFile = Path.Combine(sourceRoot, "App", "Owned.cs");
        string generatedFile = Path.Combine(sourceRoot, "obj", "Generated.g.cs");
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(sourceRoot);
        fileSystem.AddFile(sourceFile, "namespace Synthetic; public sealed class Owned { }", DateTime.UnixEpoch);
        fileSystem.AddFile(generatedFile, "namespace Synthetic; public sealed class Generated { }", DateTime.UnixEpoch);
        BenchmarkWorkObserver observer = new();
        ArchitectureSourceFileFactTraversal traversal = new(
            [typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly],
            RepositoryRoot,
            ["src"],
            preprocessorSymbols: null,
            fileSystem,
            new ArchitectureSourceFileFactIndex.ProjectOwnership(
                ProjectDiscovery: null,
                SourceRootAssemblyOwnership: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["src/App"] = "ArchLinterNet.Core.Tests"
                }),
            new ArchitectureSourceFileFactIndex.ConstructionOptions(
                ProfilingCounters: null,
                CancellationToken.None,
                MaxParallelism: 1,
                BenchmarkWorkObserver: observer));

        ArchitectureSourceFileFactTraversal.SourceScanResult result = traversal.RunSourceScan();

        Assert.Multiple(() =>
        {
            Assert.That(result.SourceFileLineCounts.Keys, Is.EquivalentTo(["src/App/Owned.cs"]));
            Assert.That(result.ConsumedSourceInputPaths, Is.EquivalentTo([Path.GetFullPath(sourceFile)]));
            Assert.That(observer.SourceOwnershipResolverLookups, Is.EqualTo(1));
            Assert.That(observer.SourceOwnershipIndexEntries, Is.EqualTo(1));
        });
    }

    private static ArchitectureSourcePathOwnershipIndex CreateIndex(
        IReadOnlyList<(string SourcePath, string AssemblyName)> ownershipEntries)
    {
        return new ArchitectureSourcePathOwnershipIndex(ownershipEntries, benchmarkWorkObserver: null);
    }

    private static string? ResolveBaseline(
        string sourcePath,
        IReadOnlyList<(string SourcePath, string AssemblyName)> ownershipEntries)
    {
        var exactMatches = ownershipEntries
            .Where(entry => string.Equals(entry.SourcePath, sourcePath, StringComparison.Ordinal))
            .ToList();
        if (exactMatches.Count == 1)
        {
            return exactMatches[0].AssemblyName;
        }

        if (exactMatches.Count > 1)
        {
            return null;
        }

        var ancestorMatches = ownershipEntries
            .Where(entry => IsSameOrDescendantPath(sourcePath, entry.SourcePath))
            .OrderByDescending(entry => entry.SourcePath.Length)
            .ToList();
        if (ancestorMatches.Count == 0)
        {
            return null;
        }

        int longestLength = ancestorMatches[0].SourcePath.Length;
        string[] owners = ancestorMatches
            .Where(entry => entry.SourcePath.Length == longestLength)
            .Select(entry => entry.AssemblyName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return owners.Length == 1 ? owners[0] : null;
    }

    private static bool IsSameOrDescendantPath(string path, string ancestor)
    {
        if (ancestor == ".")
        {
            return true;
        }

        return string.Equals(path, ancestor, StringComparison.Ordinal)
            || (path.Length > ancestor.Length
                && path.StartsWith(ancestor, StringComparison.Ordinal)
                && path[ancestor.Length] == '/');
    }

    private sealed record OwnershipCase(
        string FilePath,
        IReadOnlyList<(string SourcePath, string AssemblyName)> OwnershipEntries);
}
