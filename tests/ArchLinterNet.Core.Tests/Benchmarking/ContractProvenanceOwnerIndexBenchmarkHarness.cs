using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.PolicyImports;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;
using YamlDotNet.Serialization;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
[NonParallelizable]
public sealed class ContractProvenanceOwnerIndexBenchmarkHarness
{
    private static readonly int[] _contractCounts = [1, 8, 32];
    private static readonly int[] _projectCounts = [2, 8, 32];
    private const int Repetitions = 5;

    [Test]
    [Explicit("Captures the indexed #1134 effect with the existing #502 workload generator.")]
    public void CaptureIndexedContractMetadataBindingEffect()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        string sourceRevision = ReadSourceRevision(repositoryRoot);
        string indexSourceHash = FileSha256(Path.Combine(
            repositoryRoot,
            "src",
            "ArchLinterNet.Core",
            "Contracts",
            "ArchitecturePolicyProvenanceIndex.cs"));
        string pathSourceHash = FileSha256(Path.Combine(
            repositoryRoot,
            "src",
            "ArchLinterNet.Core",
            "Contracts",
            "PolicyImports",
            "ArchitecturePolicyProvenancePath.cs"));
        string evidenceDirectory = Path.Combine(
            repositoryRoot,
            "docs",
            "internal",
            "large-solution-benchmarking",
            "evidence",
            "issue-1134");
        IReadOnlyDictionary<(int ContractCount, int ProjectCount), BaselineSummary> baseline =
            ReadBaselineSummaries(Path.Combine(evidenceDirectory, "before.json"));
        var workloadResults = new List<WorkloadResult>();

        foreach (int contractCount in _contractCounts)
        {
            foreach (int projectCount in _projectCounts)
            {
                workloadResults.Add(CaptureWorkload(contractCount, projectCount, baseline));
            }
        }

        Directory.CreateDirectory(evidenceDirectory);
        string outputPath = Path.Combine(evidenceDirectory, "after.json");
        var evidence = new
        {
            schemaVersion = "issue-1134-owner-binding-evidence/v1",
            captureStage = "after",
            sourceRevision,
            implementationSourceSha256 = new
            {
                architecturePolicyProvenanceIndex = indexSourceHash,
                architecturePolicyProvenancePath = pathSourceHash
            },
            runtime = Environment.Version.ToString(),
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            workloadDimensions = new
            {
                contractCounts = _contractCounts,
                independentProjectCounts = _projectCounts,
                repetitions = Repetitions,
                timingBoundary = "ArchitecturePolicyProvenanceIndex constructor and Bind only",
                policyLoadBoundary = "ArchitecturePolicyDocumentLoader.Load only"
            },
            workloads = workloadResults
        };
        File.WriteAllText(outputPath, JsonSerializer.Serialize(evidence, new JsonSerializerOptions
        {
            WriteIndented = true
        }));

        TestContext.WriteLine($"Captured indexed after evidence: {outputPath}");
        TestContext.WriteLine(JsonSerializer.Serialize(workloadResults.Select(result => new
        {
            result.ContractCount,
            result.ProjectCount,
            result.ProvenanceNodeCount,
            result.ContractOwnedNodeCount,
            result.LinearPathProbeCount,
            result.IndexPathScanCount,
            result.OwnerBucketLookupCount,
            result.MetadataNodeVisits,
            result.BaselineBindingMedianMilliseconds,
            result.BindingMedianMilliseconds,
            result.BindingSpeedupVsBaseline,
            result.BaselineBindingMedianAllocatedBytes,
            result.BindingMedianAllocatedBytes,
            result.BaselineRetainedIndexMedianManagedBytesApproximate,
            result.BaselinePolicyLoadPhaseShare,
            result.PolicyLoadMedianMilliseconds,
            result.PolicyLoadPhaseShare,
            result.ExpectedLocalWorkReduction,
            result.BaselineExpectedPolicyLoadEndToEndSpeedup,
            result.PolicyLoadEndToEndSpeedupEstimate,
            result.MaximumPolicyLoadSpeedup,
            result.RetainedIndexOverheadManagedBytesApproximate,
            result.RetainedIndexMedianManagedBytesApproximate,
            result.CanonicalProvenanceSha256
        })));
    }

    private static WorkloadResult CaptureWorkload(
        int contractCount,
        int projectCount,
        IReadOnlyDictionary<(int ContractCount, int ProjectCount), BaselineSummary> baselineSummaries)
    {
        BenchmarkWorkloadDefinition definition = BenchmarkWorkloadGenerator.Create(
            $"synthetic-provenance-contracts-{contractCount}-projects-{projectCount}",
            BenchmarkTopologyShape.Linear,
            new BenchmarkDimensionSet
            {
                ProjectCount = projectCount,
                TypesPerProject = 1,
                SourceFilesPerProject = 1,
                ReferencesPerProject = 0,
                LayerCount = 2,
                SelectorPredicateTermsPerLayer = 1,
                ContractsPerWorkload = contractCount,
                SourceRootCount = 1
            });
        using BenchmarkMaterializedFixture fixture = BenchmarkFixtureMaterializer.Materialize(definition);
        ArchitecturePolicyDocumentLoader loader = new();

        ArchitectureContractDocument document = Load(loader, fixture.PolicyPath, out _);
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> expectedNodes = document.Provenance.Nodes;
        string expectedDigest = CanonicalProvenanceSha256(expectedNodes);
        int actualContractCount = GetContractEntries(document).Count;
        int nodeCount = expectedNodes.Count;
        int ownedNodeCount = CountContractOwnedNodes(document);
        long baselinePathProbes = checked((long)actualContractCount * nodeCount);
        if (!baselineSummaries.TryGetValue((actualContractCount, projectCount), out BaselineSummary? baseline))
        {
            throw new AssertionException(
                $"The #1134 baseline has no C={actualContractCount}, P={projectCount} workload.");
        }

        Assert.Multiple(() =>
        {
            Assert.That(baseline.ProvenanceNodeCount, Is.EqualTo(nodeCount));
            Assert.That(baseline.ContractOwnedNodeCount, Is.EqualTo(ownedNodeCount));
            Assert.That(baseline.CanonicalProvenanceSha256, Is.EqualTo(expectedDigest));
        });

        double[] policyLoadSamples = new double[Repetitions];
        for (int repeat = 0; repeat < Repetitions; repeat++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            long start = Stopwatch.GetTimestamp();
            _ = loader.Load(fixture.PolicyPath);
            policyLoadSamples[repeat] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        double[] bindingSamples = new double[Repetitions];
        long[] bindingAllocatedBytes = new long[Repetitions];
        for (int repeat = 0; repeat < Repetitions; repeat++)
        {
            (ArchitecturePolicyProvenanceIndex provenance, double elapsed, long allocatedBytes, _) =
                MeasureBinding(document, benchmarkWorkObserver: null);
            bindingSamples[repeat] = elapsed;
            bindingAllocatedBytes[repeat] = allocatedBytes;
            Assert.That(CanonicalProvenanceSha256(provenance.Nodes), Is.EqualTo(expectedDigest));
        }

        BenchmarkWorkObserver observer = new();
        (ArchitecturePolicyProvenanceIndex observedProvenance, _, _, _) = MeasureBinding(document, observer);
        Assert.That(CanonicalProvenanceSha256(observedProvenance.Nodes), Is.EqualTo(expectedDigest));
        Assert.Multiple(() =>
        {
            Assert.That(observer.ContractMetadataIndexPathScans, Is.EqualTo(nodeCount));
            Assert.That(observer.ContractMetadataPathProbes, Is.Zero);
            Assert.That(observer.ContractMetadataNodeVisits, Is.EqualTo(ownedNodeCount));
            Assert.That(observer.ContractMetadataOwnerBucketLookups, Is.EqualTo(actualContractCount));
        });

        long[] retainedSamples = new long[Repetitions];
        for (int repeat = 0; repeat < Repetitions; repeat++)
        {
            retainedSamples[repeat] = MeasureRetainedIndexBytes(document);
        }

        double bindingMedian = Median(bindingSamples);
        double policyLoadMedian = Median(policyLoadSamples);
        double phaseShare = policyLoadMedian <= 0 ? 0 : bindingMedian / policyLoadMedian;
        double expectedWorkAfter = nodeCount + ownedNodeCount + actualContractCount;
        double expectedWorkReduction = expectedWorkAfter <= 0 ? 0 : baselinePathProbes / expectedWorkAfter;
        double bindingSpeedup = baseline.BindingMedianMilliseconds / bindingMedian;

        return new WorkloadResult(
            actualContractCount,
            projectCount,
            nodeCount,
            ownedNodeCount,
            baselinePathProbes,
            observer.ContractMetadataIndexPathScans,
            observer.ContractMetadataOwnerBucketLookups,
            observer.ContractMetadataNodeVisits,
            baseline.BindingMedianMilliseconds,
            bindingSamples,
            bindingAllocatedBytes,
            Median(bindingSamples),
            Median(bindingAllocatedBytes.Select(value => (double)value)),
            baseline.BindingMedianAllocatedBytes,
            baseline.RetainedIndexMedianManagedBytesApproximate,
            baseline.PolicyLoadPhaseShare,
            policyLoadSamples,
            policyLoadMedian,
            phaseShare,
            expectedWorkReduction,
            baseline.ExpectedPolicyLoadEndToEndSpeedup,
            bindingSpeedup,
            EstimateAmdahlSpeedup(baseline.PolicyLoadPhaseShare, bindingSpeedup),
            baseline.PolicyLoadPhaseShare >= 1 ? double.PositiveInfinity : 1 / (1 - baseline.PolicyLoadPhaseShare),
            retainedSamples,
            Median(retainedSamples.Select(value => (double)value)),
            Median(retainedSamples.Select(value => (double)value)) - baseline.RetainedIndexMedianManagedBytesApproximate,
            expectedDigest);
    }

    private static IReadOnlyDictionary<(int ContractCount, int ProjectCount), BaselineSummary> ReadBaselineSummaries(
        string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("workloads").EnumerateArray()
            .Select(workload => new BaselineSummary(
                workload.GetProperty("ContractCount").GetInt32(),
                workload.GetProperty("ProjectCount").GetInt32(),
                workload.GetProperty("ProvenanceNodeCount").GetInt32(),
                workload.GetProperty("ContractOwnedNodeCount").GetInt32(),
                workload.GetProperty("BindingMedianMilliseconds").GetDouble(),
                workload.GetProperty("BindingMedianAllocatedBytes").GetDouble(),
                workload.GetProperty("PolicyLoadPhaseShare").GetDouble(),
                workload.GetProperty("PolicyLoadEndToEndSpeedupEstimate").GetDouble(),
                workload.GetProperty("RetainedIndexMedianManagedBytesApproximate").GetDouble(),
                workload.GetProperty("CanonicalProvenanceSha256").GetString() ?? string.Empty))
            .ToDictionary(summary => (summary.ContractCount, summary.ProjectCount));
    }

    private static ArchitectureContractDocument Load(
        ArchitecturePolicyDocumentLoader loader,
        string policyPath,
        out double elapsedMilliseconds)
    {
        long start = Stopwatch.GetTimestamp();
        ArchitectureContractDocument document = loader.Load(policyPath);
        elapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return document;
    }

    private static (ArchitecturePolicyProvenanceIndex Provenance, double ElapsedMilliseconds, long AllocatedBytes,
        BenchmarkWorkObserver? Observer) MeasureBinding(
        ArchitectureContractDocument document,
        BenchmarkWorkObserver? benchmarkWorkObserver)
    {
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var provenance = new ArchitecturePolicyProvenanceIndex(
            document.Provenance.Sources,
            document.Provenance.Nodes,
            document.Provenance.SourceContentIdentities,
            benchmarkWorkObserver);
        provenance.Bind(document);
        double elapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        GC.KeepAlive(provenance);
        return (provenance, elapsedMilliseconds, allocatedBytes, benchmarkWorkObserver);
    }

    private static long MeasureRetainedIndexBytes(ArchitectureContractDocument document)
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        ArchitecturePolicyProvenanceIndex provenance = new(
            document.Provenance.Sources,
            document.Provenance.Nodes,
            document.Provenance.SourceContentIdentities);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        long after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(provenance);
        return Math.Max(0, after - before);
    }

    private static IReadOnlyList<ContractEntry> GetContractEntries(ArchitectureContractDocument document)
    {
        var entries = new List<ContractEntry>();
        PropertyInfo[] properties = document.Contracts.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public);
        foreach (PropertyInfo property in properties)
        {
            string? group = property.GetCustomAttribute<YamlMemberAttribute>()?.Alias;
            if (group is null || property.GetValue(document.Contracts) is not System.Collections.IEnumerable values)
            {
                continue;
            }

            int index = 0;
            foreach (object? value in values)
            {
                if (value is IArchitectureContract contract)
                {
                    string path = ArchitecturePolicyProvenancePath.AppendIndex(
                        ArchitecturePolicyProvenancePath.AppendProperty(
                            ArchitecturePolicyProvenancePath.Property("contracts"), group),
                        index);
                    entries.Add(new ContractEntry(path, contract));
                }

                index++;
            }
        }

        return entries;
    }

    private static int CountContractOwnedNodes(ArchitectureContractDocument document)
    {
        string[] paths = document.Provenance.Nodes.Keys.ToArray();
        return GetContractEntries(document).Sum(entry => paths.Count(path =>
            ArchitecturePolicyProvenancePath.IsSameOrDescendant(path, entry.EffectivePath)));
    }

    private static string CanonicalProvenanceSha256(
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> nodes)
    {
        var canonical = new StringBuilder();
        foreach ((string path, ArchitecturePolicySourceLocation location) in nodes)
        {
            canonical.Append(path).Append('\t')
                .Append(location.Source.SourcePath).Append('\t')
                .Append(location.Source.Role).Append('\t')
                .Append(location.Source.SourceOrdinal.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(location.YamlPath).Append('\t')
                .Append(location.Line.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(location.Column.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(location.ContractFamily).Append('\t')
                .Append(location.ContractId).Append('\t')
                .Append(location.EncounterOrdinal.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .AppendJoin('>', location.Source.ImportChain)
                .AppendLine();
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    private static string ReadSourceRevision(string repositoryRoot)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = repositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        process.Start();
        string output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : "unknown";
    }

    private static string FileSha256(string path)
    {
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    private static double EstimateAmdahlSpeedup(double phaseShare, double localSpeedup)
    {
        double boundedShare = Math.Clamp(phaseShare, 0, 1);
        double safeSpeedup = Math.Max(double.Epsilon, localSpeedup);
        return 1 / ((1 - boundedShare) + (boundedShare / safeSpeedup));
    }

    private sealed record ContractEntry(string EffectivePath, IArchitectureContract Contract);

    private sealed record BaselineSummary(
        int ContractCount,
        int ProjectCount,
        int ProvenanceNodeCount,
        int ContractOwnedNodeCount,
        double BindingMedianMilliseconds,
        double BindingMedianAllocatedBytes,
        double PolicyLoadPhaseShare,
        double ExpectedPolicyLoadEndToEndSpeedup,
        double RetainedIndexMedianManagedBytesApproximate,
        string CanonicalProvenanceSha256);

    private sealed record WorkloadResult(
        int ContractCount,
        int ProjectCount,
        int ProvenanceNodeCount,
        int ContractOwnedNodeCount,
        long LinearPathProbeCount,
        long IndexPathScanCount,
        long OwnerBucketLookupCount,
        long MetadataNodeVisits,
        double BaselineBindingMedianMilliseconds,
        double[] BindingSamplesMilliseconds,
        long[] BindingSamplesAllocatedBytes,
        double BindingMedianMilliseconds,
        double BindingMedianAllocatedBytes,
        double BaselineBindingMedianAllocatedBytes,
        double BaselineRetainedIndexMedianManagedBytesApproximate,
        double BaselinePolicyLoadPhaseShare,
        double[] PolicyLoadSamplesMilliseconds,
        double PolicyLoadMedianMilliseconds,
        double PolicyLoadPhaseShare,
        double ExpectedLocalWorkReduction,
        double BaselineExpectedPolicyLoadEndToEndSpeedup,
        double BindingSpeedupVsBaseline,
        double PolicyLoadEndToEndSpeedupEstimate,
        double MaximumPolicyLoadSpeedup,
        long[] RetainedIndexSamplesManagedBytesApproximate,
        double RetainedIndexMedianManagedBytesApproximate,
        double RetainedIndexOverheadManagedBytesApproximate,
        string CanonicalProvenanceSha256);
}
