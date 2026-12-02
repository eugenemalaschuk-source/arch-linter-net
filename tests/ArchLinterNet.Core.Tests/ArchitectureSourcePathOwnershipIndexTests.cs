using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.IO.Abstractions;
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
        const string repositoryRoot = "/fake/repo";
        string sourceRoot = Path.Combine(repositoryRoot, "src");
        string sourceFile = Path.Combine(sourceRoot, "App", "Owned.cs");
        string generatedFile = Path.Combine(sourceRoot, "obj", "Generated.g.cs");
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(sourceRoot);
        fileSystem.AddFile(sourceFile, "namespace Synthetic; public sealed class Owned { }", DateTime.UnixEpoch);
        fileSystem.AddFile(generatedFile, "namespace Synthetic; public sealed class Generated { }", DateTime.UnixEpoch);
        BenchmarkWorkObserver observer = new();
        ArchitectureSourceFileFactTraversal traversal = new(
            [typeof(ArchitectureSourcePathOwnershipIndexTests).Assembly],
            repositoryRoot,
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
}
