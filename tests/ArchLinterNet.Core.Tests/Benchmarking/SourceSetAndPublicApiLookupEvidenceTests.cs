using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Model;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
public sealed class SourceSetAndPublicApiLookupEvidenceTests
{
    private static readonly int[] _sizes = [32, 128, 512];
    private const int ExplicitMemberCount = 8;
    private const int Repetitions = 7;
    private static readonly string[] _namespaceGlobs =
    [
        "Acme.Layer.*",
        "Acme.*.*",
        "Acme.Layer.Node0001",
        "Acme.*.Node0002",
    ];

    [Test]
    public void SourceSetLookupWorkHasDeterministicCountersAndCanonicalOutput()
    {
        foreach (int layerCount in _sizes)
        {
            SourceSetFixture fixture = CreateSourceSetFixture(layerCount);
            ArchitectureSourceSetLookupWork work = new();
            ArchitectureSourceSetExpander.SourceSetResolver resolver =
                new(fixture.Document, work: work);
            ArchitectureSourceSetResolution resolution = resolver.Resolutions.Single();
            string canonicalSha256 = CanonicalSourceSetSha256(resolver, resolution);
            long expectedScannedEntries = layerCount <= 32
                ? Enumerable.Range(layerCount - ExplicitMemberCount + 1, ExplicitMemberCount)
                    .Sum(static index => (long)index)
                : 0;
            long expectedIndexedEntries = layerCount <= 32 ? 0 : layerCount;
            long expectedMembershipProbes = layerCount <= 32 ? 0 : ExplicitMemberCount;

            Assert.Multiple(() =>
            {
                Assert.That(resolution.ResolvedSources, Is.EqualTo(fixture.ExpectedSources));
                Assert.That(work.NamespaceGlobCandidateChecks,
                    Is.EqualTo((long)layerCount * _namespaceGlobs.Length));
                Assert.That(work.NamespaceGlobParses, Is.EqualTo(_namespaceGlobs.Length));
                Assert.That(work.ExplicitMemberMembershipQueries, Is.EqualTo(ExplicitMemberCount));
                Assert.That(work.ExplicitMemberMembershipProbes, Is.EqualTo(expectedMembershipProbes));
                Assert.That(work.ExplicitMemberUniverseEntriesScanned, Is.EqualTo(expectedScannedEntries));
                Assert.That(work.ExplicitMemberUniverseEntriesIndexed, Is.EqualTo(expectedIndexedEntries));
                Assert.That(work.LayerUniverseMaterializations, Is.EqualTo(1));
                Assert.That(work.LayerUniverseEntriesMaterialized, Is.EqualTo(layerCount));
                Assert.That(canonicalSha256, Is.EqualTo(CanonicalSourceSetSha256(fixture)));
            });
        }
    }

    [Test]
    public void PublicApiWildcardLookupWorkHasDeterministicCountersAndCanonicalOutput()
    {
        foreach (int wildcardCount in _sizes)
        {
            foreach (int actualIdentityCount in _sizes)
            {
                PublicApiSnapshotEntry[] declared = CreateWildcardDeclarations(wildcardCount);
                PublicApiSnapshotEntry[] actual = CreateActualEntries(actualIdentityCount);
                PublicApiSnapshotDiffWork work = new();
                PublicApiDelta delta = PublicApiSnapshotDiffer.DiffWithWork(declared, actual, work);

                Assert.Multiple(() =>
                {
                    Assert.That(work.WildcardBindingLookups, Is.EqualTo(wildcardCount));
                    Assert.That(work.ActualIdentityGroupsScannedForWildcardBinding, Is.Zero);
                    Assert.That(work.ActualIdentityGroupsIndexedForWildcardBinding,
                        Is.EqualTo(actualIdentityCount));
                    Assert.That(delta.Changed, Has.Count.EqualTo(Math.Min(wildcardCount, actualIdentityCount)));
                    Assert.That(delta.Removed, Has.Count.EqualTo(Math.Max(wildcardCount - actualIdentityCount, 0)));
                    Assert.That(delta.Added, Has.Count.EqualTo(Math.Max(actualIdentityCount - wildcardCount, 0)));
                    Assert.That(CanonicalDeltaSha256(delta),
                        Is.EqualTo(CanonicalDeltaSha256(PublicApiSnapshotDiffer.Diff(declared, actual))));
                });
            }
        }
    }

    [Test, Explicit("Captures issue #1143 lookup work, timing, allocation, and canonical evidence.")]
    public void CaptureLookupEvidence()
    {
        List<string> sourceSetHashes = [];
        foreach (int size in _sizes)
        {
            sourceSetHashes.Add(CaptureSourceSetSamples(size));
        }

        List<string> publicApiHashes = [];
        foreach (int wildcardCount in _sizes)
        {
            foreach (int actualIdentityCount in _sizes)
            {
                publicApiHashes.Add(CapturePublicApiSamples(wildcardCount, actualIdentityCount));
            }
        }

        Assert.That(sourceSetHashes, Has.Count.EqualTo(_sizes.Length));
        Assert.That(publicApiHashes, Has.Count.EqualTo(_sizes.Length * _sizes.Length));
    }

    private static string CaptureSourceSetSamples(int layerCount)
    {
        SourceSetFixture fixture = CreateSourceSetFixture(layerCount);
        ArchitectureSourceSetLookupWork work = new();
        ArchitectureSourceSetExpander.SourceSetResolver observedResolver =
            new(fixture.Document, work: work);
        string canonicalSha256 = CanonicalSourceSetSha256(observedResolver, observedResolver.Resolutions.Single());
        List<SourceSetSample> samples = [];

        // Warm the same operation before collecting individual samples.
        _ = MeasureSourceSet(fixture.Document);
        for (int repeat = 1; repeat <= Repetitions; repeat++)
        {
            samples.Add(MeasureSourceSet(fixture.Document));
        }

        TestContext.WriteLine(JsonSerializer.Serialize(new
        {
            family = "source-set-layer-universe",
            sourceRevision = Environment.GetEnvironmentVariable("ARCH_LINTERNET_BENCHMARK_REVISION")
                ?? "working-tree",
            runtime = Environment.Version.ToString(),
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            layerCount,
            explicitMemberCount = ExplicitMemberCount,
            authoredNamespaceGlobs = _namespaceGlobs.Length,
            namespaceGlobCandidateChecks = work.NamespaceGlobCandidateChecks,
            namespaceGlobParses = work.NamespaceGlobParses,
            explicitMemberMembershipQueries = work.ExplicitMemberMembershipQueries,
            explicitMemberMembershipProbes = work.ExplicitMemberMembershipProbes,
            explicitMemberUniverseEntriesScanned = work.ExplicitMemberUniverseEntriesScanned,
            explicitMemberUniverseEntriesIndexed = work.ExplicitMemberUniverseEntriesIndexed,
            layerUniverseMaterializations = work.LayerUniverseMaterializations,
            layerUniverseEntriesMaterialized = work.LayerUniverseEntriesMaterialized,
            medianElapsedMilliseconds = Median(samples.Select(sample => sample.ElapsedMilliseconds)),
            elapsedMillisecondsSamples = samples.Select(sample => sample.ElapsedMilliseconds).ToArray(),
            medianAllocatedBytes = Median(samples.Select(sample => (double)sample.AllocatedBytes)),
            allocatedBytesSamples = samples.Select(sample => sample.AllocatedBytes).ToArray(),
            medianRetainedManagedBytesApproximate = Median(
                samples.Select(sample => (double)sample.RetainedManagedBytesApproximate)),
            retainedManagedBytesApproximateSamples = samples
                .Select(sample => sample.RetainedManagedBytesApproximate).ToArray(),
            canonicalSha256
        }));

        return canonicalSha256;
    }

    private static string CapturePublicApiSamples(int wildcardCount, int actualIdentityCount)
    {
        PublicApiSnapshotEntry[] declared = CreateWildcardDeclarations(wildcardCount);
        PublicApiSnapshotEntry[] actual = CreateActualEntries(actualIdentityCount);
        PublicApiSnapshotDiffWork work = new();
        PublicApiDelta observedDelta = PublicApiSnapshotDiffer.DiffWithWork(declared, actual, work);
        string canonicalSha256 = CanonicalDeltaSha256(observedDelta);
        List<PublicApiSample> samples = [];

        _ = MeasurePublicApi(declared, actual);
        for (int repeat = 1; repeat <= Repetitions; repeat++)
        {
            samples.Add(MeasurePublicApi(declared, actual));
        }

        TestContext.WriteLine(JsonSerializer.Serialize(new
        {
            family = "public-api-legacy-wildcard-binding",
            sourceRevision = Environment.GetEnvironmentVariable("ARCH_LINTERNET_BENCHMARK_REVISION")
                ?? "working-tree",
            runtime = Environment.Version.ToString(),
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            wildcardCount,
            actualIdentityCount,
            wildcardBindingLookups = work.WildcardBindingLookups,
            actualIdentityGroupsScannedForWildcardBinding = work.ActualIdentityGroupsScannedForWildcardBinding,
            actualIdentityGroupsIndexedForWildcardBinding = work.ActualIdentityGroupsIndexedForWildcardBinding,
            medianElapsedMilliseconds = Median(samples.Select(sample => sample.ElapsedMilliseconds)),
            elapsedMillisecondsSamples = samples.Select(sample => sample.ElapsedMilliseconds).ToArray(),
            medianAllocatedBytes = Median(samples.Select(sample => (double)sample.AllocatedBytes)),
            allocatedBytesSamples = samples.Select(sample => sample.AllocatedBytes).ToArray(),
            retainedMemory = new
            {
                status = "not-measured",
                reason = "The binding lookup is a temporary local structure; this in-process harness does not measure per-call peak retained memory. Allocated bytes are measured."
            },
            canonicalSha256
        }));

        return canonicalSha256;
    }

    private static SourceSetSample MeasureSourceSet(ArchitectureContractDocument document)
    {
        long retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        ArchitectureSourceSetExpander.SourceSetResolver resolver = new(document);
        double elapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        long retainedBytes = GC.GetTotalMemory(forceFullCollection: true) - retainedBefore;
        GC.KeepAlive(resolver);

        return new SourceSetSample(elapsedMilliseconds, allocatedBytes, retainedBytes);
    }

    private static PublicApiSample MeasurePublicApi(
        IReadOnlyCollection<PublicApiSnapshotEntry> declared,
        IReadOnlyCollection<PublicApiSnapshotEntry> actual)
    {
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        PublicApiDelta delta = PublicApiSnapshotDiffer.Diff(declared, actual);
        double elapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        GC.KeepAlive(delta);

        return new PublicApiSample(elapsedMilliseconds, allocatedBytes);
    }

    private static SourceSetFixture CreateSourceSetFixture(int layerCount)
    {
        Dictionary<string, ArchitectureLayer> layers = new(StringComparer.Ordinal);
        for (int index = 1; index <= layerCount; index++)
        {
            layers.Add($"Acme.Layer.Node{index:D4}", new ArchitectureLayer());
        }

        string[] universe = layers.Keys.ToArray();
        string[] members = universe[^ExplicitMemberCount..];
        ArchitectureContractDocument document = new()
        {
            Layers = layers,
            SourceSets = new Dictionary<string, ArchitectureSourceSet>(StringComparer.Ordinal)
            {
                ["layers"] = new()
                {
                    Kind = ArchitectureSourceSetKind.Layer,
                    Members = members.ToList(),
                    Globs = _namespaceGlobs.ToList(),
                },
            },
        };

        return new SourceSetFixture(
            document,
            universe.OrderBy(source => source, StringComparer.Ordinal).ToArray());
    }

    private static PublicApiSnapshotEntry[] CreateWildcardDeclarations(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index => new PublicApiSnapshotEntry(
                PublicApiSnapshotDiffer.WildcardAssembly,
                $"method Synthetic.Api.Type{index:D5}.Call(): System.Void"))
            .ToArray();
    }

    private static PublicApiSnapshotEntry[] CreateActualEntries(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index => new PublicApiSnapshotEntry(
                "Synthetic.Assembly",
                $"method Synthetic.Api.Type{index:D5}.Call(): System.Int32"))
            .ToArray();
    }

    private static string CanonicalSourceSetSha256(
        ArchitectureSourceSetExpander.SourceSetResolver resolver,
        ArchitectureSourceSetResolution resolution)
    {
        IEnumerable<string> canonical = resolution.ResolvedSources
            .Select(source => $"{source}|{resolver.SelectorFor(resolution.Name, source)}");
        return Sha256(string.Join('\n', canonical));
    }

    private static string CanonicalSourceSetSha256(SourceSetFixture fixture)
    {
        // Every explicit member is visited before the globs and retains its own selector.
        var explicitMembers = fixture.Document.SourceSets["layers"].Members.ToHashSet(StringComparer.Ordinal);
        IEnumerable<string> canonical = fixture.ExpectedSources.Select(source =>
            $"{source}|{(explicitMembers.Contains(source) ? source : _namespaceGlobs[0])}");
        return Sha256(string.Join('\n', canonical));
    }

    private static string CanonicalDeltaSha256(PublicApiDelta delta)
    {
        IEnumerable<string> canonical = delta.Added.Select(entry =>
                $"added|{entry.AssemblyName}|{entry.Signature}|{entry.PreviousSignature}")
            .Concat(delta.Removed.Select(entry =>
                $"removed|{entry.AssemblyName}|{entry.Signature}|{entry.PreviousSignature}"))
            .Concat(delta.Changed.Select(entry =>
                $"changed|{entry.AssemblyName}|{entry.Signature}|{entry.PreviousSignature}"));
        return Sha256(string.Join('\n', canonical));
    }

    private static string Sha256(string value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] ordered = values.Order().ToArray();
        int middle = ordered.Length / 2;
        return ordered.Length % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2
            : ordered[middle];
    }

    private sealed record SourceSetFixture(
        ArchitectureContractDocument Document,
        string[] ExpectedSources);

    private sealed record SourceSetSample(
        double ElapsedMilliseconds,
        long AllocatedBytes,
        long RetainedManagedBytesApproximate);

    private sealed record PublicApiSample(double ElapsedMilliseconds, long AllocatedBytes);
}
