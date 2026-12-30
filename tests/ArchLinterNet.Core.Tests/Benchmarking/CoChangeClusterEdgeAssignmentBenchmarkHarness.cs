using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.History.Evidence;
using ArchLinterNet.Core.History.Git;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
[NonParallelizable]
public sealed class CoChangeClusterEdgeAssignmentBenchmarkHarness
{
    private const int SampleCount = 9;
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Test]
    public void NullThresholdSkipsClusterWorkAndInstrumentation()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput input = ReadWorkloads(repositoryRoot)
            .Single(static workload => workload.WorkloadId == "synthetic-history-cochange-disconnected-small");
        CoChangeFixture fixture = CreateFixture(input);
        BenchmarkWorkObserver observer = new();

        CoChangeGraph graph = new CoChangeGraphBuilder(CreateConfiguration(null), observer)
            .Build(fixture.Files, fixture.Commits, []);

        Assert.Multiple(() =>
        {
            Assert.That(graph.Clusters, Is.Empty);
            Assert.That(observer.CoChangeClusterEdgeVisits, Is.Zero);
            Assert.That(observer.CoChangeClusterBuildElapsedTicks, Is.Zero);
        });
    }

    [Test]
    public void CatalogClusterShapesAssignEachQualifiedEdgeOnce()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput[] inputs = ReadWorkloads(repositoryRoot)
            .Where(static input => input.WorkloadId.EndsWith("-small", StringComparison.Ordinal))
            .ToArray();

        Assert.That(inputs, Has.Length.EqualTo(2));
        foreach (BenchmarkHistoryWorkloadInput input in inputs)
        {
            CoChangeFixture fixture = CreateFixture(input);
            BenchmarkWorkObserver observer = new();
            const decimal Threshold = 0m;
            CoChangeGraph graph = new CoChangeGraphBuilder(CreateConfiguration(Threshold), observer)
                .Build(fixture.Files, fixture.Commits, []);
            CoChangeFixture reversedFixture = new(fixture.Files.Reverse().ToArray(), fixture.Commits.Reverse().ToArray());
            CoChangeGraph reversed = Build(reversedFixture, withObserver: false);
            CoChangePair[] qualifyingBaseEdges = graph.BaseEdges
                .Where(edge => edge.CombinedCoChange >= Threshold)
                .ToArray();
            CoChangePair[] assignedEdges = graph.Clusters
                .SelectMany(static cluster => cluster.Edges)
                .ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(observer.CoChangeClusterEdgeVisits, Is.EqualTo(input.Dimensions["edge_count"]), input.WorkloadId);
                Assert.That(graph.Clusters, Has.Count.EqualTo(input.Dimensions["component_count"]), input.WorkloadId);
                Assert.That(graph.Clusters.Sum(static cluster => cluster.Edges.Count), Is.EqualTo(input.Dimensions["edge_count"]), input.WorkloadId);
                Assert.That(assignedEdges, Is.EquivalentTo(qualifyingBaseEdges), input.WorkloadId);
                Assert.That(
                    graph.Clusters.All(static cluster => cluster.Edges.All(edge =>
                        cluster.Members.Contains(edge.First)
                        && cluster.Members.Contains(edge.Second)
                        && edge.Cohort == cluster.Cohort)),
                    Is.True,
                    $"{input.WorkloadId}: every assigned edge must connect members of its cluster cohort.");
                Assert.That(ClusterIdentity(reversed), Is.EqualTo(ClusterIdentity(graph)), input.WorkloadId);
                if (input.Family == "co_change_disconnected_components")
                {
                    Assert.That(graph.Clusters.All(static cluster => cluster.Members.Count == 2 && cluster.Edges.Count == 1), Is.True);
                }
                else
                {
                    Assert.That(graph.Clusters.Single().Members, Has.Count.EqualTo(input.Dimensions["vertex_count"]));
                }
            });
        }
    }

    [Test]
    [Explicit("Environment-labelled before/after evidence for issue #1140; reuses #502/#1123 History workloads.")]
    [CancelAfter(600_000)]
    public void CaptureCoChangeClusterEvidence()
    {
        string stage = Environment.GetEnvironmentVariable("ARCH_LINTERNET_COCHANGE_CAPTURE_STAGE") ?? string.Empty;
        Assert.That(stage, Is.AnyOf("before", "after"),
            "Set ARCH_LINTERNET_COCHANGE_CAPTURE_STAGE to before or after.");

        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput[] inputs = ReadWorkloads(repositoryRoot).ToArray();
        Assert.That(inputs, Has.Length.EqualTo(6));
        object[] workloads = inputs.Select(input => CaptureWorkload(input, stage)).ToArray();
        var evidence = new
        {
            schemaVersion = "issue-1140-cochange-cluster-edge-assignment-evidence/v2",
            captureStage = stage,
            capturedAtUtc = DateTimeOffset.UtcNow,
            sourceRevision = ReadSourceRevision(repositoryRoot),
            trackedCheckoutDirty = IsTrackedCheckoutDirty(repositoryRoot),
            builderSourceSha256 = ReadBuilderSourceSha256(repositoryRoot),
            captureHarnessSourceSha256 = ReadCaptureHarnessSourceSha256(repositoryRoot),
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            serverGc = System.Runtime.GCSettings.IsServerGC,
            measurementBoundary = "CoChangeGraphBuilder.Build over prebuilt canonical logical files and commit evidence; cluster timer covers threshold filtering, cohort component discovery, edge assignment, and canonical cluster sorting.",
            preImplementationEffectContract = new
            {
                currentWork = "For a disconnected cohort with E independent edges and K=E components, the existing per-component edge filter examines E*K edges. A dense cohort has one component and examines E edges.",
                targetWork = "Build component membership once, then examine each threshold-qualified edge once for component assignment, plus existing canonical sorting.",
                expectedLocalEffect = "The 5,000-edge disconnected catalog shape drops component-assignment edge visits from 25,000,000 to 5,000. Dense shapes remain E visits; required sorting remains.",
                successCriterion = "Every disconnected workload records E visits after the change and every canonical cluster SHA-256 matches its before capture. The 5,000-edge disconnected median cluster-build time is at least 2x lower, while dense and small unobserved build medians show no repeatable slowdown above 10% and no retained-heap increase above 25%.",
                killCriterion = "Reject on any canonical cluster hash mismatch, disconnected work above E visits after the change, less than 2x lower median cluster time at E=5,000, or repeatable dense/small unobserved build slowdown above 10% or retained-heap growth above 25%.",
                memoryBoundary = "Per-thread allocated bytes and approximate retained managed-heap delta are measured; process peak working set is not measured.",
                observerOverheadMethod = "Nine paired samples alternate unobserved-first and observed-first order; report the median paired observed-minus-unobserved graph-build time as a diagnostic. Negative deltas are runtime and GC measurement noise, not negative observer cost."
            },
            workloads
        };

        string evidenceDirectory = Path.Combine(
            repositoryRoot,
            "docs",
            "internal",
            "large-solution-benchmarking",
            "evidence",
            "issue-1140");
        Directory.CreateDirectory(evidenceDirectory);
        string evidencePath = Path.Combine(evidenceDirectory, stage == "before" ? "before.json" : "after.json");
        byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(evidence, _jsonOptions);
        File.WriteAllBytes(evidencePath, serialized);
        TestContext.Out.WriteLine($"Captured issue #1140 {stage} evidence: {evidencePath}");
        TestContext.Out.WriteLine(Encoding.UTF8.GetString(serialized));
    }

    private static object CaptureWorkload(BenchmarkHistoryWorkloadInput input, string stage)
    {
        CoChangeFixture fixture = CreateFixture(input);
        CoChangeGraph warmup = Build(fixture, withObserver: false);
        CoChangeGraph observedWarmup = Build(fixture, withObserver: true);
        string canonicalClusterSha256 = ClusterIdentity(warmup);
        Assert.That(warmup.Clusters, Has.Count.EqualTo(input.Dimensions["component_count"]), input.WorkloadId);
        Assert.That(ClusterIdentity(observedWarmup), Is.EqualTo(canonicalClusterSha256), input.WorkloadId);
        GC.KeepAlive(warmup);
        GC.KeepAlive(observedWarmup);

        List<object> samples = new(SampleCount);
        List<decimal> unobservedBuildMilliseconds = new(SampleCount);
        List<decimal> observedBuildMilliseconds = new(SampleCount);
        List<decimal> clusterBuildMilliseconds = new(SampleCount);
        List<decimal> pairedObservedMinusUnobservedGraphBuildMilliseconds = new(SampleCount);
        for (int ordinal = 0; ordinal < SampleCount; ordinal++)
        {
            bool observedRunFirst = ordinal % 2 == 1;
            RunSample unobserved;
            RunSample observed;
            if (observedRunFirst)
            {
                observed = CaptureSample(fixture, withObserver: true);
                unobserved = CaptureSample(fixture, withObserver: false);
            }
            else
            {
                unobserved = CaptureSample(fixture, withObserver: false);
                observed = CaptureSample(fixture, withObserver: true);
            }

            Assert.That(unobserved.CanonicalClusterSha256, Is.EqualTo(canonicalClusterSha256), input.WorkloadId);
            Assert.That(observed.CanonicalClusterSha256, Is.EqualTo(canonicalClusterSha256), input.WorkloadId);

            long edgeCount = input.Dimensions["edge_count"];
            long componentCount = input.Dimensions["component_count"];
            long expectedVisits = stage == "before" && input.Family == "co_change_disconnected_components"
                ? checked(edgeCount * componentCount)
                : edgeCount;
            Assert.That(observed.CoChangeClusterEdgeVisits, Is.EqualTo(expectedVisits), input.WorkloadId);
            decimal pairedDelta = observed.BuildMilliseconds - unobserved.BuildMilliseconds;
            unobservedBuildMilliseconds.Add(unobserved.BuildMilliseconds);
            observedBuildMilliseconds.Add(observed.BuildMilliseconds);
            clusterBuildMilliseconds.Add(observed.ClusterBuildMilliseconds);
            pairedObservedMinusUnobservedGraphBuildMilliseconds.Add(pairedDelta);
            samples.Add(new
            {
                sampleNumber = ordinal + 1,
                observedRunFirst,
                unobservedBuildMilliseconds = unobserved.BuildMilliseconds,
                unobservedAllocatedBytes = unobserved.AllocatedBytes,
                unobservedRetainedManagedHeapDeltaBytes = unobserved.RetainedManagedHeapDeltaBytes,
                observedBuildMilliseconds = observed.BuildMilliseconds,
                clusterBuildMilliseconds = observed.ClusterBuildMilliseconds,
                coChangeClusterEdgeVisits = observed.CoChangeClusterEdgeVisits,
                observedAllocatedBytes = observed.AllocatedBytes,
                observedRetainedManagedHeapDeltaBytes = observed.RetainedManagedHeapDeltaBytes,
                pairedObservedMinusUnobservedGraphBuildMilliseconds = pairedDelta,
                canonicalClusterSha256 = observed.CanonicalClusterSha256
            });
        }

        decimal medianUnobservedBuild = Median(unobservedBuildMilliseconds);
        decimal medianObservedBuild = Median(observedBuildMilliseconds);
        decimal medianClusterBuild = Median(clusterBuildMilliseconds);
        decimal medianObserverDelta = Median(pairedObservedMinusUnobservedGraphBuildMilliseconds);
        decimal clusterPhaseShare = medianObservedBuild == 0 ? 0 : medianClusterBuild / medianObservedBuild;
        return new
        {
            workloadId = input.WorkloadId,
            family = input.Family,
            catalogInputSha256 = input.InputSha256,
            catalogExpectedShapeSha256 = input.ExpectedOutputSha256,
            dimensions = input.Dimensions,
            canonicalClusterSha256,
            edgeCount = input.Dimensions["edge_count"],
            componentCount = input.Dimensions["component_count"],
            clusterEdgeVisitCount = stage == "before" && input.Family == "co_change_disconnected_components"
                ? checked((long)input.Dimensions["edge_count"] * input.Dimensions["component_count"])
                : input.Dimensions["edge_count"],
            medianUnobservedGraphBuildMilliseconds = medianUnobservedBuild,
            medianObservedGraphBuildMilliseconds = medianObservedBuild,
            medianClusterBuildMilliseconds = medianClusterBuild,
            medianPairedObservedMinusUnobservedGraphBuildMilliseconds = medianObserverDelta,
            targetPhaseShareOfGraphBuild = clusterPhaseShare,
            maximumGraphBuildSpeedupIfClusterPhaseWereZero = clusterPhaseShare >= 1
                ? (decimal?)null
                : 1m / (1m - clusterPhaseShare),
            samples
        };
    }

    private static RunSample CaptureSample(CoChangeFixture fixture, bool withObserver)
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long startTicks = Stopwatch.GetTimestamp();
        BenchmarkWorkObserver? observer = withObserver ? new BenchmarkWorkObserver() : null;
        CoChangeGraph graph = new CoChangeGraphBuilder(CreateConfiguration(0m), observer)
            .Build(fixture.Files, fixture.Commits, []);
        decimal buildMilliseconds = (decimal)Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        long heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        string identity = ClusterIdentity(graph);
        GC.KeepAlive(graph);
        return new RunSample(
            buildMilliseconds,
            observer is null ? 0 : observer.CoChangeClusterBuildElapsedTicks * 1000m / Stopwatch.Frequency,
            observer?.CoChangeClusterEdgeVisits ?? 0,
            allocatedBytes,
            heapAfter - heapBefore,
            identity);
    }

    private static CoChangeGraph Build(CoChangeFixture fixture, bool withObserver)
    {
        return new CoChangeGraphBuilder(CreateConfiguration(0m), withObserver ? new BenchmarkWorkObserver() : null)
            .Build(fixture.Files, fixture.Commits, []);
    }

    private static CoChangeFixture CreateFixture(BenchmarkHistoryWorkloadInput input)
    {
        int vertexCount = input.Dimensions["vertex_count"];
        List<FileEvent>[] eventsByVertex = Enumerable.Range(0, vertexCount).Select(static _ => new List<FileEvent>()).ToArray();
        List<CommitEvidence> commits = [];
        int sequence = 1;
        foreach (BenchmarkHistoryInputRecord edge in input.Records.Where(static record => record.Kind == "co_change_edge"))
        {
            string commitId = CommitId(sequence++);
            eventsByVertex[edge.First].Add(new FileEvent(commitId, FileEventKind.Modify, LineCountStatus.Text, 0, 0, null, null));
            eventsByVertex[edge.Second!.Value].Add(new FileEvent(commitId, FileEventKind.Modify, LineCountStatus.Text, 0, 0, null, null));
            commits.Add(CreateCommit(commitId));
        }

        LogicalFile[] files = Enumerable.Range(0, vertexCount)
            .Select(index => new LogicalFile($"src/file-{index:000000}.cs", [], eventsByVertex[index]))
            .ToArray();
        return new CoChangeFixture(files, commits);
    }

    private static HistoryAnalysisConfiguration CreateConfiguration(decimal? threshold)
    {
        return new HistoryAnalysisConfiguration
        {
            Weights = new HistoryAnalysisWeightProfiles
            {
                CoChange = new HistoryCoChangeWeightProfile { Commit = 1m, Task = 0m }
            },
            Thresholds = new HistoryAnalysisThresholds { CoChangeSignificance = threshold }
        };
    }

    private static CommitEvidence CreateCommit(string id)
    {
        var objectId = GitObjectId.FromBytes(Convert.FromHexString(id));
        byte[] identityBytes = "Fixture <fixture@example.com> 0 +0000"u8.ToArray();
        var identity = GitIdentityHeader.Parse("author", identityBytes, id);
        GitCommit commit = new(objectId, default, [], identity, identity, [], []);
        return new CommitEvidence(commit, "fixture@example.com", [], []);
    }

    private static string CommitId(int sequence)
    {
        byte[] bytes = new byte[20];
        BinaryPrimitives.WriteInt32BigEndian(bytes, sequence);
        return GitObjectId.FromBytes(bytes).Hex;
    }

    private static string ClusterIdentity(CoChangeGraph graph)
    {
        StringBuilder text = new();
        foreach (CoChangeCluster cluster in graph.Clusters)
        {
            text.Append((int)cluster.Cohort.First).Append(':').Append((int)cluster.Cohort.Second).Append('|')
                .Append(string.Join(',', cluster.Members.Select(static member => member.CanonicalPath))).Append('|')
                .Append(string.Join(',', cluster.Edges.Select(static edge =>
                    $"{edge.First.CanonicalPath}:{edge.Second.CanonicalPath}:{edge.CombinedCoChange!.Value.ToString("F9", CultureInfo.InvariantCulture)}")))
                .Append('|').Append(cluster.Maximum.ToString("F9", CultureInfo.InvariantCulture))
                .Append('|').Append(cluster.Aggregate.ToString("F9", CultureInfo.InvariantCulture)).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    private static IEnumerable<BenchmarkHistoryWorkloadInput> ReadWorkloads(string repositoryRoot)
    {
        return BenchmarkHistoryInputFactory.ReadCatalog(repositoryRoot)
            .Where(static input => input.OwnerIssue == "#1140")
            .OrderBy(static input => input.WorkloadId, StringComparer.Ordinal);
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] ordered = values.Order().ToArray();
        return ordered[ordered.Length / 2];
    }

    private static string ReadSourceRevision(string repositoryRoot)
    {
        return RunGit(repositoryRoot, "rev-parse", "HEAD");
    }

    private static bool IsTrackedCheckoutDirty(string repositoryRoot)
    {
        return RunGit(repositoryRoot, "status", "--porcelain", "--untracked-files=no").Length > 0;
    }

    private static string ReadBuilderSourceSha256(string repositoryRoot)
    {
        string path = Path.Combine(repositoryRoot, "src", "ArchLinterNet.Core", "History", "Evidence", "CoChangeGraphBuilder.cs");
        return ReadSourceSha256(path);
    }

    private static string ReadCaptureHarnessSourceSha256(string repositoryRoot)
    {
        string path = Path.Combine(
            repositoryRoot,
            "tests",
            "ArchLinterNet.Core.Tests",
            "Benchmarking",
            "CoChangeClusterEdgeAssignmentBenchmarkHarness.cs");
        return ReadSourceSha256(path);
    }

    private static string ReadSourceSha256(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    private static string RunGit(string repositoryRoot, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start git for benchmark provenance.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Could not capture benchmark provenance: {error}");
        return output.Trim();
    }

    private sealed record CoChangeFixture(IReadOnlyList<LogicalFile> Files, IReadOnlyList<CommitEvidence> Commits);

    private sealed record RunSample(
        decimal BuildMilliseconds,
        decimal ClusterBuildMilliseconds,
        long CoChangeClusterEdgeVisits,
        long AllocatedBytes,
        long RetainedManagedHeapDeltaBytes,
        string CanonicalClusterSha256);

}
