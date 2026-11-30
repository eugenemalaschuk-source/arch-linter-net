using System.Diagnostics;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

// Issue #1133 success/kill criterion evidence: a Unity-shaped mixed tree where both the allowed
// source directories and the excluded build-output subtree scale independently. Timing calls only
// the public API on both revisions; canonical outputs and visit counts are observed once outside
// the timed region.
public sealed partial class DirectoryPruningBenchmarkHarness
{
    [Test]
    [CancelAfter(600_000)]
    public void MeasureMixedUnityShapedTree()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: one project; A allowed directories of five .cs files each plus E excluded " +
            "files under a top-level obj tree; both dimensions scale. Timing uses public APIs only; " +
            "instrumentation runs once outside the timed region.");

        Dictionary<string, BuildStateSample> samples = [];
        foreach ((int allowed, int excluded) in new[] { (8, 8000), (200, 0), (200, 800), (200, 8000), (800, 8000) })
        {
            string name = $"mixed-a{allowed}-e{excluded}";
            using Fixture fixture = new(name);
            for (int directory = 0; directory < allowed; directory++)
            {
                for (int file = 0; file < 5; file++)
                {
                    _ = fixture.Write($"D{directory:000}/F{file}.cs",
                        $"namespace Allowed; public class A{directory}_{file} {{}}");
                }
            }

            for (int file = 0; file < excluded; file++)
            {
                _ = fixture.Write($"obj/Debug/Deep/G{file / 100}/E{file:0000}.cs",
                    $"namespace Excluded; public class E{file} {{}}");
            }

            BuildStateSample sample = MeasureBuildState(fixture.ProjectPath, fixture.Root);
            samples.Add(name, sample);
            WriteBuildStateLine(name, (allowed * 5) + excluded, sample);
        }

        BuildStateSample zero = samples["mixed-a200-e0"];
        BuildStateSample small = samples["mixed-a200-e800"];
        BuildStateSample large = samples["mixed-a200-e8000"];

        // Issue #1133 kill criterion: with the allowed tree held constant, growing a fully
        // excluded subtree must not change any canonical output or any deterministic visit count.
        // Any mismatch fails the benchmark just like a digest/input-set difference in a unit test.
        Assert.Multiple(() =>
        {
            Assert.That(small.Fingerprint.Digest, Is.EqualTo(zero.Fingerprint.Digest));
            Assert.That(large.Fingerprint.Digest, Is.EqualTo(zero.Fingerprint.Digest));
            Assert.That(small.Manifest.Digest, Is.EqualTo(zero.Manifest.Digest));
            Assert.That(large.Manifest.Digest, Is.EqualTo(zero.Manifest.Digest));
            Assert.That(small.Manifest.Eligibility, Is.EqualTo(zero.Manifest.Eligibility));
            Assert.That(large.Manifest.Eligibility, Is.EqualTo(zero.Manifest.Eligibility));
            Assert.That(Ineligibility(small), Is.EqualTo(Ineligibility(zero)));
            Assert.That(Ineligibility(large), Is.EqualTo(Ineligibility(zero)));
            Assert.That(small.Fingerprint.Directories, Is.EqualTo(zero.Fingerprint.Directories));
            Assert.That(small.Fingerprint.Files, Is.EqualTo(zero.Fingerprint.Files));
            Assert.That(large.Fingerprint.Directories, Is.EqualTo(zero.Fingerprint.Directories));
            Assert.That(large.Fingerprint.Files, Is.EqualTo(zero.Fingerprint.Files));
            Assert.That(large.Manifest.Directories, Is.EqualTo(zero.Manifest.Directories));
            Assert.That(large.Manifest.Files, Is.EqualTo(zero.Manifest.Files));
        });

        TestContext.Out.WriteLine(
            "criterion=issue-1133; kill_if=canonical_mismatch_or_visit_counts_growing_with_excluded_files; " +
            "fixed_allowed_directories=200; excluded_files=0/800/8000; result=PASS");
    }

    [Test]
    [CancelAfter(600_000)]
    public void MeasureDiscoveryAllowedDirectories()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: discovery; one project; N allowed directories of five .cs files each with no " +
            "excluded segment; timing uses the public parsing/inventory API with the production " +
            "ArchitectureFileSystem.Real, and enumeration requests are counted in an untimed pass.");

        foreach (int count in new[] { 8, 200, 800 })
        {
            using Fixture fixture = new($"discovery-allowed-{count}");
            for (int directory = 0; directory < count; directory++)
            {
                for (int file = 0; file < 5; file++)
                {
                    _ = fixture.Write($"D{directory:000}/F{file}.cs",
                        $"namespace Allowed; public class A{directory}_{file} {{}}");
                }
            }

            List<double> parseMs = [];
            List<double> inventoryMs = [];
            for (int sample = 0; sample < SampleCount; sample++)
            {
                var stopwatch = Stopwatch.StartNew();
                _ = ArchitectureProjectFileParser.Parse(
                    fixture.ProjectPath, ArchitectureFileSystem.Real, benchmarkWorkObserver: null);
                stopwatch.Stop();
                parseMs.Add(stopwatch.Elapsed.TotalMilliseconds);

                stopwatch.Restart();
                using ArchitectureProjectSourceInventory inventory = new(ArchitectureFileSystem.Real, null, null);
                _ = inventory.BeginProject(fixture.ProjectDirectory);
                stopwatch.Stop();
                inventoryMs.Add(stopwatch.Elapsed.TotalMilliseconds);
            }

            RecordingFileSystem requests = new(ArchitectureFileSystem.Real);
            _ = ArchitectureProjectFileParser.Parse(fixture.ProjectPath, requests, benchmarkWorkObserver: null);
            int parserRequests = requests.Requests.Count;
            requests.Requests.Clear();
            using (ArchitectureProjectSourceInventory inventory = new(requests, null, null))
            {
                _ = inventory.BeginProject(fixture.ProjectDirectory);
            }

            TestContext.Out.WriteLine(
                $"shape=discovery-allowed; allowed_dirs={count}; " +
                $"parse_ms_median={Median(parseMs):F3}; inventory_ms_median={Median(inventoryMs):F3}; " +
                $"parser_enumeration_requests={parserRequests}; inventory_enumeration_requests={requests.Requests.Count}");
        }
    }

    private static string Ineligibility(BuildStateSample sample)
    {
        return string.Join('|', sample.Manifest.Reasons);
    }
}
