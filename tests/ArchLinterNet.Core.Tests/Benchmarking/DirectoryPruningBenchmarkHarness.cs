using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

// Issue #1133 hardware-sensitive before/after evidence. The public-API paths in this file compile
// unchanged on the pre-change revision; internal visit counters are discovered by reflection and
// reported as "not-measured" on revisions that predate the observation seam. Deterministic
// counters are exact; wall/allocation samples are environment-labelled, never universal speedups.
[TestFixture]
[NonParallelizable]
[Explicit("Issue #1133 before/after evidence; measures excluded-subtree enumeration.")]
[Category("Benchmark")]
public sealed partial class DirectoryPruningBenchmarkHarness
{
    private const int SampleCount = 3;
    private const int BatchSize = 10;

    [Test]
    [CancelAfter(600_000)]
    public void MeasureBuildStateExcludedSubtree()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: one project; N=.cs files under a single top-level obj/Debug/Deep subtree; " +
            "one valid Class1.cs; hash + manifest computed three batches of ten calls per shape.");
        TestContext.Out.WriteLine(
            "note: constructed_file_count is a fixture property, not a measured visit count; " +
            "instrumented_visits use the internal observation seam when the revision has it.");

        foreach (int count in new[] { 8, 800, 8000 })
        {
            using Fixture fixture = new($"excluded-{count}");
            for (int index = 0; index < count; index++)
            {
                _ = fixture.Write($"obj/Debug/Deep/Group{index / 100}/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            BuildStateSample sample = MeasureBuildState(fixture.ProjectPath, fixture.Root);
            WriteBuildStateLine($"excluded-{count}", count, sample);
        }
    }

    [Test]
    [CancelAfter(600_000)]
    public void MeasureSharedRootExcludedSubtree()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "First Ice shaped shared root: ten Unity-like .csproj files and 200 source files in " +
            "one root directory (ten projects share the same root), plus 2,000 files under a " +
            "single top-level obj subtree. Every project is measured separately in sequence; " +
            "digests differ only because each project file is itself an input.");

        string root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-shared-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            for (int project = 1; project <= 10; project++)
            {
                File.WriteAllText(Path.Combine(root, $"Project{project}.csproj"),
                    $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>Project{project}" +
                    "</AssemblyName><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            }
            for (int file = 1; file <= 200; file++)
            {
                File.WriteAllText(Path.Combine(root, $"Type{file:000}.cs"),
                    $"namespace Shared; public class T{file} {{}}");
            }
            for (int file = 1; file <= 2000; file++)
            {
                string excluded = Path.Combine(root, "obj", "Debug", "Deep", $"G{file / 100}", $"E{file:0000}.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(excluded)!);
                File.WriteAllText(excluded, $"namespace Excluded; public class E{file} {{}}");
            }

            List<FingerprintObservations> fingerprints = [];
            List<ManifestObservations> manifests = [];
            for (int project = 1; project <= 10; project++)
            {
                string projectPath = Path.Combine(root, $"Project{project}.csproj");
                BuildStateSample sample = MeasureBuildState(projectPath, root);
                fingerprints.Add(sample.Fingerprint);
                manifests.Add(sample.Manifest);
                WriteBuildStateLine($"shared-root-p{project}", 2000, sample, project);
            }

            // Canonical outputs are compared per project, never merged: each project's inputs
            // include its own csproj, so the digests are expected to differ while eligibility,
            // reason counts, input counts and visit counts must stay identical.
            Assert.Multiple(() =>
            {
                Assert.That(manifests.Select(observed => observed.Eligibility).Distinct().Count(), Is.EqualTo(1));
                Assert.That(manifests.Select(observed => observed.Reasons.Count).Distinct().Count(), Is.EqualTo(1));
                Assert.That(manifests.Select(observed => observed.Inputs.Count).Distinct().Count(), Is.EqualTo(1));
                Assert.That(fingerprints.Select(observed => observed.Directories).Distinct().Count(), Is.EqualTo(1));
            });
            TestContext.Out.WriteLine(
                $"shape=shared-root-summary; projects=10; " +
                $"distinct_fingerprints={fingerprints.Select(observed => observed.Digest).Distinct().Count()}; " +
                $"distinct_manifest_digests={manifests.Select(observed => observed.Digest).Distinct().Count()}; " +
                $"distinct_input_counts={manifests.Select(observed => observed.Inputs.Count).Distinct().Count()}; " +
                $"eligibility={manifests[0].Eligibility}");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [CancelAfter(600_000)]
    public void MeasureAllowedDirectoriesWithoutExcludedSubtrees()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: one project; N allowed directories of five .cs files each, no bin/obj or " +
            "other excluded subtree. This isolates the fixed cost of the new walk, which issues " +
            "a file enumeration and a directory enumeration per visited directory.");

        foreach (int count in new[] { 8, 200, 800 })
        {
            using Fixture fixture = new($"allowed-{count}");
            for (int directory = 0; directory < count; directory++)
            {
                for (int file = 0; file < 5; file++)
                {
                    _ = fixture.Write($"Allowed/D{directory:000}/F{file}.cs",
                        $"namespace Allowed; public class A{directory}_{file} {{}}");
                }
            }

            BuildStateSample sample = MeasureBuildState(fixture.ProjectPath, fixture.Root);
            WriteBuildStateLine($"allowed-directories-{count}", count * 5, sample);
            // The base revision predates the observation seam and reports -1 (not-measured);
            // only assert the deterministic count when this revision actually instrumented it.
            if (sample.Fingerprint.Files >= 0)
            {
                Assert.That(sample.Fingerprint.Files, Is.GreaterThanOrEqualTo(count * 5));
            }
        }
    }

    [Test]
    [CancelAfter(600_000)]
    public void MeasureDiscoveryAnySegmentPruning()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: one project; N=.cs files under src/Feature/bin (excluded by discovery's " +
            "any-segment rule, included by build-state's top-level-only rule); enumeration " +
            "requests are exact deterministic counters.");

        foreach (int count in new[] { 8, 800, 8000 })
        {
            using Fixture fixture = new($"discovery-{count}");
            for (int index = 0; index < count; index++)
            {
                _ = fixture.Write($"src/Feature/bin/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            RecordingFileSystem fileSystem = new(ArchitectureFileSystem.Real);
            List<double> parseMs = [];
            List<double> inventoryMs = [];

            for (int sample = 0; sample < SampleCount; sample++)
            {
                fileSystem.Requests.Clear();
                var stopwatch = Stopwatch.StartNew();
                _ = ArchitectureProjectFileParser.Parse(
                    fixture.ProjectPath, fileSystem, benchmarkWorkObserver: null);
                stopwatch.Stop();
                double parseElapsed = stopwatch.Elapsed.TotalMilliseconds;
                parseMs.Add(parseElapsed);
                int parseRequests = fileSystem.Requests.Count;

                fileSystem.Requests.Clear();
                stopwatch.Restart();
                using ArchitectureProjectSourceInventory inventory = new(fileSystem, null, null);
                _ = inventory.BeginProject(fixture.ProjectDirectory);
                stopwatch.Stop();
                inventoryMs.Add(stopwatch.Elapsed.TotalMilliseconds);

                TestContext.Out.WriteLine(
                    $"shape=discovery; sample={sample}; excluded_files={count}; " +
                    $"parser_enumeration_requests={parseRequests}; " +
                    $"inventory_enumeration_requests={fileSystem.Requests.Count}; " +
                    $"parse_ms={parseElapsed:F3}");
            }

            TestContext.Out.WriteLine(
                $"shape=discovery-summary; excluded_files={count}; " +
                $"parse_ms_median={Median(parseMs):F3}; inventory_ms_median={Median(inventoryMs):F3}");
        }
    }

    // Timing calls only the public API with identical source on base and candidate. Reflection
    // discovery and observation callbacks run once outside the timed region so they cannot
    // advantage or penalize either revision.
    private static void TimeFingerprint(string projectPath, string root)
    {
        _ = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, root, CancellationToken.None);
    }

    private static void TimeManifest(string projectPath, string root)
    {
        _ = EvaluatedBuildInputManifestCollector.Collect(projectPath, root, cancellationToken: CancellationToken.None);
    }

    private static BuildStateSample MeasureBuildState(string projectPath, string root)
    {
        List<double> hashMs = [];
        List<double> manifestMs = [];
        List<long> allocated = [];

        for (int sample = 0; sample < SampleCount; sample++)
        {
            long beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
            var stopwatch = Stopwatch.StartNew();
            for (int iteration = 0; iteration < BatchSize; iteration++)
            {
                TimeFingerprint(projectPath, root);
            }
            stopwatch.Stop();
            hashMs.Add(stopwatch.Elapsed.TotalMilliseconds);

            stopwatch.Restart();
            for (int iteration = 0; iteration < BatchSize; iteration++)
            {
                TimeManifest(projectPath, root);
            }
            stopwatch.Stop();
            manifestMs.Add(stopwatch.Elapsed.TotalMilliseconds);
            allocated.Add(Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated));
        }

        FingerprintObservations observedFingerprint = ObserveFingerprint(projectPath, root);
        ManifestObservations observedManifest = ObserveManifest(projectPath, root);

        // Canonical outputs must come from the public production API. The observation callbacks
        // route through the explicit walk, so assert that walk agrees with production before using
        // its visit counters. This keeps parity evidence tied to the implementation being timed.
        string publicFingerprint = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(
            projectPath, root, CancellationToken.None);
        EvaluatedBuildInputManifestV1 publicManifest = EvaluatedBuildInputManifestCollector.Collect(
            projectPath, root, cancellationToken: CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(observedFingerprint.Digest, Is.EqualTo(publicFingerprint));
            Assert.That(observedManifest.Digest, Is.EqualTo(publicManifest.Digest));
            Assert.That(observedManifest.Eligibility, Is.EqualTo(publicManifest.Eligibility));
            Assert.That(observedManifest.Reasons, Is.EqualTo(publicManifest.IneligibilityReasons));
            Assert.That(observedManifest.Inputs, Is.EqualTo(publicManifest.Inputs));
        });

        FingerprintObservations fingerprint = new(
            publicFingerprint, observedFingerprint.Directories, observedFingerprint.Files);
        ManifestObservations manifest = new(
            publicManifest.Digest, publicManifest.Eligibility, publicManifest.IneligibilityReasons,
            publicManifest.Inputs, observedManifest.Directories, observedManifest.Files);
        return new BuildStateSample(hashMs, manifestMs, allocated, fingerprint, manifest);
    }

    private static void WriteBuildStateLine(
        string shape,
        int constructedFiles,
        BuildStateSample sample,
        int project = 0)
    {
        string projectField = project > 0 ? $"project={project}; " : string.Empty;
        TestContext.Out.WriteLine(
            $"shape=build-state; name={shape}; {projectField}constructed_files={constructedFiles}; " +
            $"batch={BatchSize}; hash_ms_per_batch_median={Median(sample.HashMs):F3}; " +
            $"manifest_ms_per_batch_median={Median(sample.ManifestMs):F3}; " +
            $"allocated_bytes_per_batch_median={Median(sample.Allocated)}; " +
            $"instrumented_dir_visits={FormatCount(sample.Fingerprint.Directories)}; " +
            $"instrumented_file_visits={FormatCount(sample.Fingerprint.Files)}; " +
            $"manifest_dir_visits={FormatCount(sample.Manifest.Directories)}; " +
            $"manifest_file_visits={FormatCount(sample.Manifest.Files)}; " +
            $"fingerprint={sample.Fingerprint.Digest}; manifest_digest={sample.Manifest.Digest}; " +
            $"eligibility={sample.Manifest.Eligibility}; " +
            $"ineligibility_reasons=[{string.Join('|', sample.Manifest.Reasons)}]; " +
            $"inputs=[{string.Join(';', sample.Manifest.Inputs)}]");
    }

    private static string FormatCount(long value)
    {
        return value < 0 ? "not-measured" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static FingerprintObservations ObserveFingerprint(string projectPath, string root)
    {
        MethodInfo? method = typeof(BuildStateCanonicalHasher).GetMethod(
            "ComputeBuildInputFingerprint",
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types:
            [
                typeof(string), typeof(string), typeof(Action<string>), typeof(Action<string>),
                typeof(CancellationToken)
            ],
            modifiers: null);
        if (method is null)
        {
            return new FingerprintObservations(
                BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, root, CancellationToken.None),
                -1, -1);
        }

        long directories = 0;
        long files = 0;
        string result = (string)method.Invoke(
            null,
            [projectPath, root, (Action<string>)(_ => directories++), (Action<string>)(_ => files++), CancellationToken.None])!;
        return new FingerprintObservations(result, directories, files);
    }

    private static ManifestObservations ObserveManifest(string projectPath, string root)
    {
        MethodInfo? method = typeof(EvaluatedBuildInputManifestCollector).GetMethod(
            "Collect",
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types:
            [
                typeof(string), typeof(string), typeof(string), typeof(string), typeof(string),
                typeof(string), typeof(Action<string>), typeof(Action<string>), typeof(CancellationToken)
            ],
            modifiers: null);
        if (method is null)
        {
            EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(
                projectPath, root, cancellationToken: CancellationToken.None);
            return new ManifestObservations(
                manifest.Digest, manifest.Eligibility, manifest.IneligibilityReasons, manifest.Inputs, -1, -1);
        }

        long directories = 0;
        long files = 0;
        var result = (EvaluatedBuildInputManifestV1)method.Invoke(
            null,
            [
                projectPath, root, null, null, null, null,
                (Action<string>)(_ => directories++), (Action<string>)(_ => files++), CancellationToken.None
            ])!;
        return new ManifestObservations(
            result.Digest, result.Eligibility, result.IneligibilityReasons, result.Inputs, directories, files);
    }

    private static void WriteEnvironment()
    {
        string root = new ArchitectureRepositoryRootResolver().Resolve();
        TestContext.Out.WriteLine($"revision={ReadRevision(root)}");
        TestContext.Out.WriteLine($"runtime={RuntimeInformation.FrameworkDescription}");
        TestContext.Out.WriteLine($"os={RuntimeInformation.OSDescription}");
        TestContext.Out.WriteLine(
            $"processors={Environment.ProcessorCount}; gc_server={System.Runtime.GCSettings.IsServerGC}");
    }

    private static string ReadRevision(string root)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                UseShellExecute = false
            })!;
            return process.StandardOutput.ReadToEnd().Trim();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            return "not available: " + ex.Message;
        }
    }

    private static long Median(IEnumerable<long> values)
    {
        long[] sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private readonly record struct FingerprintObservations(string Digest, long Directories, long Files);

    private readonly record struct ManifestObservations(
        string Digest,
        CacheEligibility Eligibility,
        IReadOnlyList<string> Reasons,
        IReadOnlyList<string> Inputs,
        long Directories,
        long Files);

    private readonly record struct BuildStateSample(
        List<double> HashMs,
        List<double> ManifestMs,
        List<long> Allocated,
        FingerprintObservations Fingerprint,
        ManifestObservations Manifest);

    private sealed class Fixture : IDisposable
    {
        public Fixture(string name)
        {
            Root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-eval-" + name + "-" + Guid.NewGuid().ToString("N"));
            ProjectDirectory = Path.Combine(Root, "src", "Fixture");
            Directory.CreateDirectory(ProjectDirectory);
            ProjectPath = Path.Combine(ProjectDirectory, "Fixture.csproj");
            _ = Write("Fixture.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>" +
                "<AssemblyName>Fixture</AssemblyName><TargetFramework>net10.0</TargetFramework>" +
                "</PropertyGroup></Project>");
            _ = Write("Class1.cs", "namespace Fixture; public class C {} ");
        }

        public string Root { get; }
        public string ProjectDirectory { get; }
        public string ProjectPath { get; }

        public string Write(string relativePath, string content)
        {
            string full = Path.Combine(ProjectDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class RecordingFileSystem(IArchitectureFileSystem inner) : IArchitectureFileSystem
    {
        public List<string> Requests { get; } = [];

        public bool FileExists(string path)
        {
            return inner.FileExists(path);
        }

        public string ReadAllText(string path)
        {
            return inner.ReadAllText(path);
        }

        public IEnumerable<string> ReadLines(string path)
        {
            return inner.ReadLines(path);
        }

        public bool DirectoryExists(string path)
        {
            return inner.DirectoryExists(path);
        }

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            Requests.Add(path);
            return inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            Requests.Add(path);
            return inner.EnumerateDirectories(path, searchPattern, searchOption);
        }

        public DateTime GetLastWriteTimeUtc(string path)
        {
            return inner.GetLastWriteTimeUtc(path);
        }

        public string GetCurrentDirectory()
        {
            return inner.GetCurrentDirectory();
        }
    }
}
