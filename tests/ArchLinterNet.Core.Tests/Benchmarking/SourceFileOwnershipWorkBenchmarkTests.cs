using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.Profiling;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
public sealed class SourceFileOwnershipWorkBenchmarkTests
{
    private static readonly string _sourceRevision =
        Environment.GetEnvironmentVariable("ARCH_LINTERNET_BENCHMARK_REVISION") ?? "working-tree";
    private const string TestAssemblyName = "ArchLinterNet.Core.Tests";
    private const int SyntheticFilePathDepth = 4;
    private const int SyntheticAncestorProbeDepth = 2;
    private static readonly int[] _projectCounts = [2, 8, 24];
    private static readonly int[] _sourceFileCounts = [8, 32, 96];

    [TestCase(2, 8)]
    [TestCase(2, 32)]
    [TestCase(2, 96)]
    [TestCase(8, 8)]
    [TestCase(8, 32)]
    [TestCase(8, 96)]
    [TestCase(24, 8)]
    [TestCase(24, 32)]
    [TestCase(24, 96)]
    public void IndexedSourceOwnershipWorkUsesExpectedCounters(int projectCount, int sourceFileCount)
    {
        Fixture fixture = CreateFixture(projectCount, sourceFileCount);
        BenchmarkWorkObserver observer = new();
        ArchitectureSourceFileFactTraversal.SourceScanResult result =
            CreateTraversal(fixture, observer).RunSourceScan();

        Assert.Multiple(() =>
        {
            Assert.That(observer.SourceOwnershipResolverLookups, Is.EqualTo(sourceFileCount));
            Assert.That(result.SourceFileLineCounts, Has.Count.EqualTo(sourceFileCount));
            Assert.That(result.SourceMap, Has.Count.EqualTo(sourceFileCount));
            Assert.That(result.SourceMap.Keys.All(key => key.AssemblyName == TestAssemblyName), Is.True);
            Assert.That(observer.SourceOwnershipIndexEntries, Is.EqualTo(projectCount));
            Assert.That(observer.SourceOwnershipExactPathProbes, Is.EqualTo(sourceFileCount));
            Assert.That(observer.SourceOwnershipDirectoryCacheMisses, Is.EqualTo(sourceFileCount));
            Assert.That(observer.SourceOwnershipDirectoryCacheHits, Is.Zero);
            Assert.That(observer.SourceOwnershipDirectoryCacheStores,
                Is.EqualTo(Math.Min(projectCount, sourceFileCount)));
            // Each cache miss walks the feature directory and then its owning project directory.
            Assert.That(observer.SourceOwnershipAncestorPathProbes,
                Is.EqualTo(SyntheticAncestorProbeDepth * observer.SourceOwnershipDirectoryCacheMisses));
        });

        Assert.That(GetCanonicalSha256(result), Is.EqualTo(GetExpectedCanonicalSha256(sourceFileCount)));
    }

    [Test]
    [Explicit("Captures issue #1131 indexed source-ownership work and resource evidence.")]
    public void CaptureIndexedSourceOwnershipEvidence()
    {
        ArchitectureSourceFileFactTraversal.SourceScanResult warmup =
            RunScan(projectCount: 2, sourceFileCount: 2, benchmarkWorkObserver: null);
        Assert.That(warmup.SourceMap, Is.Not.Empty);
        List<Sample> samples = [];

        foreach (int projectCount in _projectCounts)
        {
            foreach (int sourceFileCount in _sourceFileCounts)
            {
                Fixture fixture = CreateFixture(projectCount, sourceFileCount);
                for (int repeat = 0; repeat < 5; repeat++)
                {
                    Sample sample = Measure(fixture, projectCount, sourceFileCount);
                    samples.Add(sample);
                    TestContext.WriteLine(JsonSerializer.Serialize(new
                    {
                        sourceRevision = _sourceRevision,
                        runtime = Environment.Version.ToString(),
                        os = RuntimeInformation.OSDescription,
                        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                        processorCount = Environment.ProcessorCount,
                        projectCount = sample.ProjectCount,
                        sourceFileCount = sample.SourceFileCount,
                        repetition = repeat + 1,
                        pathDepth = SyntheticFilePathDepth,
                        resolverLookups = sample.ResolverLookups,
                        indexEntries = sample.IndexEntries,
                        exactPathProbes = sample.ExactPathProbes,
                        ancestorPathProbes = sample.AncestorPathProbes,
                        directoryCacheHits = sample.DirectoryCacheHits,
                        directoryCacheMisses = sample.DirectoryCacheMisses,
                        directoryCacheStores = sample.DirectoryCacheStores,
                        indexedPreparationPlusResolutionElapsedMilliseconds =
                            sample.IndexedPreparationPlusResolutionElapsedMilliseconds,
                        sourceOwnershipResolutionElapsedMilliseconds =
                            sample.SourceOwnershipResolutionElapsedMilliseconds,
                        indexPreparationElapsedMilliseconds = sample.IndexPreparationElapsedMilliseconds,
                        indexPreparationAllocatedBytes = sample.IndexPreparationAllocatedBytes,
                        sourceScanElapsedMilliseconds = sample.SourceScanElapsedMilliseconds,
                        ownershipAllocatedBytes = sample.OwnershipAllocatedBytes,
                        ownershipAllocatedBytesPerFile = sample.OwnershipAllocatedBytesPerFile,
                        retainedIndexManagedBytesApproximate = sample.RetainedIndexManagedBytesApproximate,
                        preparationElapsedMilliseconds = sample.PreparationElapsedMilliseconds,
                        preparationAllocatedBytes = sample.PreparationAllocatedBytes,
                        preparationRetainedManagedBytesApproximate =
                            sample.PreparationRetainedManagedBytesApproximate,
                        canonicalSha256 = sample.CanonicalSha256
                    }));
                }
            }
        }

        foreach (IGrouping<(int ProjectCount, int SourceFileCount), Sample> shape in samples
                     .GroupBy(sample => (sample.ProjectCount, sample.SourceFileCount))
                     .OrderBy(group => group.Key.ProjectCount)
                     .ThenBy(group => group.Key.SourceFileCount))
        {
            Sample[] repetitions = shape.ToArray();
            Sample representative = repetitions[0];

            TestContext.WriteLine(JsonSerializer.Serialize(new
            {
                sourceRevision = _sourceRevision,
                runtime = Environment.Version.ToString(),
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processorCount = Environment.ProcessorCount,
                projectCount = representative.ProjectCount,
                sourceFileCount = representative.SourceFileCount,
                pathDepth = SyntheticFilePathDepth,
                exactMatches = 0,
                resolverLookups = representative.ResolverLookups,
                indexEntries = representative.IndexEntries,
                exactPathProbes = representative.ExactPathProbes,
                ancestorPathProbes = representative.AncestorPathProbes,
                directoryCacheHits = representative.DirectoryCacheHits,
                directoryCacheMisses = representative.DirectoryCacheMisses,
                directoryCacheStores = representative.DirectoryCacheStores,
                ownershipPhaseShare = Median(repetitions.Select(sample => sample.OwnershipPhaseShare)),
                ownershipPhaseShareMin = repetitions.Min(sample => sample.OwnershipPhaseShare),
                ownershipPhaseShareMax = repetitions.Max(sample => sample.OwnershipPhaseShare),
                indexedPreparationPlusResolutionElapsedMilliseconds = Median(
                    repetitions.Select(sample => sample.IndexedPreparationPlusResolutionElapsedMilliseconds)),
                indexedPreparationPlusResolutionElapsedMillisecondsMin = repetitions.Min(
                    sample => sample.IndexedPreparationPlusResolutionElapsedMilliseconds),
                indexedPreparationPlusResolutionElapsedMillisecondsMax = repetitions.Max(
                    sample => sample.IndexedPreparationPlusResolutionElapsedMilliseconds),
                sourceOwnershipResolutionElapsedMilliseconds = Median(
                    repetitions.Select(sample => sample.SourceOwnershipResolutionElapsedMilliseconds)),
                indexPreparationElapsedMilliseconds = Median(
                    repetitions.Select(sample => sample.IndexPreparationElapsedMilliseconds)),
                indexPreparationAllocatedBytes = Median(
                    repetitions.Select(sample => (double)sample.IndexPreparationAllocatedBytes)),
                sourceScanElapsedMilliseconds = Median(repetitions.Select(sample => sample.SourceScanElapsedMilliseconds)),
                sourceScanElapsedMillisecondsMin = repetitions.Min(sample => sample.SourceScanElapsedMilliseconds),
                sourceScanElapsedMillisecondsMax = repetitions.Max(sample => sample.SourceScanElapsedMilliseconds),
                ownershipAllocatedBytes = Median(repetitions.Select(sample => (double)sample.OwnershipAllocatedBytes)),
                ownershipAllocatedBytesPerFile = Median(repetitions.Select(sample => sample.OwnershipAllocatedBytesPerFile)),
                retainedIndexManagedBytesApproximate = Median(
                    repetitions.Select(sample => (double)sample.RetainedIndexManagedBytesApproximate)),
                preparationElapsedMilliseconds = Median(repetitions.Select(sample => sample.PreparationElapsedMilliseconds)),
                preparationAllocatedBytes = Median(repetitions.Select(sample => (double)sample.PreparationAllocatedBytes)),
                preparationRetainedManagedBytesApproximate = Median(repetitions.Select(sample => (double)sample.PreparationRetainedManagedBytesApproximate)),
                canonicalSha256 = representative.CanonicalSha256
            }));
        }
    }

    private static Sample Measure(Fixture fixture, int projectCount, int sourceFileCount)
    {
        BenchmarkWorkObserver observer = new();
        long retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long preparationStart = Stopwatch.GetTimestamp();
        ArchitectureSourceFileFactTraversal traversal = CreateTraversal(fixture, observer);
        double preparationElapsedMilliseconds = Stopwatch.GetElapsedTime(preparationStart).TotalMilliseconds;
        long preparationAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        long preparationRetainedBytes = GC.GetTotalMemory(forceFullCollection: true) - retainedBefore;
        GC.KeepAlive(traversal);

        long scanStart = Stopwatch.GetTimestamp();
        ArchitectureSourceFileFactTraversal.SourceScanResult result = traversal.RunSourceScan();
        double sourceScanElapsedMilliseconds = Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds;
        long ownershipElapsedTicks = observer.SourceOwnershipIndexPreparationElapsedTicks
            + observer.SourceOwnershipResolutionElapsedTicks;
        long scanElapsedTicks = Stopwatch.GetElapsedTime(scanStart).Ticks;
        double indexedPreparationPlusResolutionElapsedMilliseconds =
            TimeSpan.FromTicks(ownershipElapsedTicks).TotalMilliseconds;
        double ownershipPhaseShare = scanElapsedTicks == 0 ? 0 : (double)ownershipElapsedTicks / scanElapsedTicks;

        string canonicalSha256 = GetCanonicalSha256(result);

        return new Sample(
            projectCount,
            sourceFileCount,
            observer.SourceOwnershipResolverLookups,
            observer.SourceOwnershipIndexEntries,
            observer.SourceOwnershipExactPathProbes,
            observer.SourceOwnershipAncestorPathProbes,
            observer.SourceOwnershipDirectoryCacheHits,
            observer.SourceOwnershipDirectoryCacheMisses,
            observer.SourceOwnershipDirectoryCacheStores,
            ownershipPhaseShare,
            indexedPreparationPlusResolutionElapsedMilliseconds,
            TimeSpan.FromTicks(observer.SourceOwnershipResolutionElapsedTicks).TotalMilliseconds,
            TimeSpan.FromTicks(observer.SourceOwnershipIndexPreparationElapsedTicks).TotalMilliseconds,
            observer.SourceOwnershipIndexPreparationAllocatedBytes,
            sourceScanElapsedMilliseconds,
            observer.SourceOwnershipResolverAllocatedBytes,
            (double)observer.SourceOwnershipResolverAllocatedBytes / sourceFileCount,
            MeasureIndexRetainedManagedBytesApproximate(projectCount),
            preparationElapsedMilliseconds,
            preparationAllocatedBytes,
            preparationRetainedBytes,
            canonicalSha256);
    }

    private static ArchitectureSourceFileFactTraversal.SourceScanResult RunScan(
        int projectCount,
        int sourceFileCount,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        Fixture fixture = CreateFixture(projectCount, sourceFileCount);
        return CreateTraversal(fixture, benchmarkWorkObserver).RunSourceScan();
    }

    private static ArchitectureSourceFileFactTraversal CreateTraversal(
        Fixture fixture,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        return new ArchitectureSourceFileFactTraversal(
            [typeof(SourceFileOwnershipWorkBenchmarkTests).Assembly],
            fixture.RepositoryRoot,
            ["src"],
            preprocessorSymbols: null,
            fixture.FileSystem,
            new ArchitectureSourceFileFactIndex.ProjectOwnership(
                ProjectDiscovery: null,
                SourceRootAssemblyOwnership: fixture.Ownership),
            new ArchitectureSourceFileFactIndex.ConstructionOptions(
                ProfilingCounters: null,
                CancellationToken: CancellationToken.None,
                MaxParallelism: 1,
                BenchmarkWorkObserver: benchmarkWorkObserver));
    }

    private static Fixture CreateFixture(int projectCount, int sourceFileCount)
    {
        const string RepositoryRoot = "/fake/repo";
        string absoluteSourceRoot = Path.Combine(RepositoryRoot, "src");
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(absoluteSourceRoot);
        Dictionary<string, string> ownership = new(StringComparer.Ordinal);

        for (int projectIndex = 0; projectIndex < projectCount; projectIndex++)
        {
            ownership.Add($"src/Project{projectIndex:D3}", TestAssemblyName);
        }

        for (int fileIndex = 0; fileIndex < sourceFileCount; fileIndex++)
        {
            string relativePath = $"src/Project000/Feature{fileIndex:D3}/Type{fileIndex:D3}.cs";
            string absolutePath = Path.Combine(RepositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string source = $"namespace Synthetic.SourceOwnership; public sealed class Type{fileIndex:D3} {{ }}";
            fileSystem.AddFile(absolutePath, source, DateTime.UnixEpoch);
        }

        return new Fixture(RepositoryRoot, fileSystem, ownership);
    }

    private static string GetCanonicalSha256(ArchitectureSourceFileFactTraversal.SourceScanResult result)
    {
        string canonical = string.Join('\n', result.SourceMap
            .OrderBy(entry => entry.Key.AssemblyName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.FullTypeName, StringComparer.Ordinal)
            .SelectMany(entry => entry.Value
                .OrderBy(declaration => declaration.FilePath, StringComparer.Ordinal)
                .Select(declaration => $"{entry.Key.AssemblyName}\t{entry.Key.FullTypeName}\t{declaration.FilePath}")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string GetExpectedCanonicalSha256(int sourceFileCount)
    {
        string canonical = string.Join('\n', Enumerable.Range(0, sourceFileCount)
            .Select(fileIndex =>
                $"{TestAssemblyName}\tSynthetic.SourceOwnership.Type{fileIndex:D3}\tsrc/Project000/Feature{fileIndex:D3}/Type{fileIndex:D3}.cs"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static long MeasureIndexRetainedManagedBytesApproximate(int projectCount)
    {
        (string SourcePath, string AssemblyName)[] ownershipEntries = Enumerable.Range(0, projectCount)
            .Select(projectIndex => ($"src/Project{projectIndex:D3}", TestAssemblyName))
            .ToArray();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        ArchitectureSourcePathOwnershipIndex index = new(ownershipEntries, benchmarkWorkObserver: null);
        long retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(index);
        return retainedAfter - retainedBefore;
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    private sealed record Fixture(
        string RepositoryRoot,
        FakeArchitectureFileSystem FileSystem,
        IReadOnlyDictionary<string, string> Ownership);

    private sealed record Sample(
        int ProjectCount,
        int SourceFileCount,
        long ResolverLookups,
        long IndexEntries,
        long ExactPathProbes,
        long AncestorPathProbes,
        long DirectoryCacheHits,
        long DirectoryCacheMisses,
        long DirectoryCacheStores,
        double OwnershipPhaseShare,
        double IndexedPreparationPlusResolutionElapsedMilliseconds,
        double SourceOwnershipResolutionElapsedMilliseconds,
        double IndexPreparationElapsedMilliseconds,
        long IndexPreparationAllocatedBytes,
        double SourceScanElapsedMilliseconds,
        long OwnershipAllocatedBytes,
        double OwnershipAllocatedBytesPerFile,
        long RetainedIndexManagedBytesApproximate,
        double PreparationElapsedMilliseconds,
        long PreparationAllocatedBytes,
        long PreparationRetainedManagedBytesApproximate,
        string CanonicalSha256);
}
