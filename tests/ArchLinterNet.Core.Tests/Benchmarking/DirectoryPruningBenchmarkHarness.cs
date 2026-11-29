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
public sealed class DirectoryPruningBenchmarkHarness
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

        foreach (var count in new[] { 8, 800, 8000 })
        {
            using Fixture fixture = new($"excluded-{count}");
            for (var index = 0; index < count; index++)
            {
                fixture.Write($"obj/Debug/Deep/Group{index / 100}/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            var hashMs = new List<double>();
            var manifestMs = new List<double>();
            var allocated = new List<long>();
            FingerprintObservations fingerprint = default;
            ManifestObservations manifest = default;

            for (var sample = 0; sample < SampleCount; sample++)
            {
                var beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
                var stopwatch = Stopwatch.StartNew();
                for (var iteration = 0; iteration < BatchSize; iteration++)
                {
                    fingerprint = MeasureFingerprint(fixture.ProjectPath, fixture.Root);
                }
                stopwatch.Stop();
                hashMs.Add(stopwatch.Elapsed.TotalMilliseconds);

                stopwatch.Restart();
                for (var iteration = 0; iteration < BatchSize; iteration++)
                {
                    manifest = MeasureManifest(fixture.ProjectPath, fixture.Root);
                }
                stopwatch.Stop();
                manifestMs.Add(stopwatch.Elapsed.TotalMilliseconds);
                allocated.Add(Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated));
            }

            WriteBuildStateLine($"excluded-{count}", count, hashMs, manifestMs, allocated, fingerprint, manifest);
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
            "single top-level obj subtree.");

        var root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-shared-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            for (var project = 1; project <= 10; project++)
            {
                File.WriteAllText(Path.Combine(root, $"Project{project}.csproj"),
                    $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>Project{project}" +
                    "</AssemblyName><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            }
            for (var file = 1; file <= 200; file++)
            {
                File.WriteAllText(Path.Combine(root, $"Type{file:000}.cs"),
                    $"namespace Shared; public class T{file} {{}}");
            }
            for (var file = 1; file <= 2000; file++)
            {
                var excluded = Path.Combine(root, "obj", "Debug", "Deep", $"G{file / 100}", $"E{file:0000}.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(excluded)!);
                File.WriteAllText(excluded, $"namespace Excluded; public class E{file} {{}}");
            }

            var projectPath = Path.Combine(root, "Project1.csproj");
            var hashMs = new List<double>();
            var manifestMs = new List<double>();
            var allocated = new List<long>();
            FingerprintObservations fingerprint = default;
            ManifestObservations manifest = default;

            for (var sample = 0; sample < SampleCount; sample++)
            {
                var beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
                var stopwatch = Stopwatch.StartNew();
                for (var iteration = 0; iteration < BatchSize; iteration++)
                {
                    fingerprint = MeasureFingerprint(projectPath, root);
                }
                stopwatch.Stop();
                hashMs.Add(stopwatch.Elapsed.TotalMilliseconds);

                stopwatch.Restart();
                for (var iteration = 0; iteration < BatchSize; iteration++)
                {
                    manifest = MeasureManifest(projectPath, root);
                }
                stopwatch.Stop();
                manifestMs.Add(stopwatch.Elapsed.TotalMilliseconds);
                allocated.Add(Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated));
            }

            WriteBuildStateLine("shared-root-10-projects", 2000, hashMs, manifestMs, allocated, fingerprint, manifest);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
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

        foreach (var count in new[] { 8, 800, 8000 })
        {
            using Fixture fixture = new($"discovery-{count}");
            for (var index = 0; index < count; index++)
            {
                fixture.Write($"src/Feature/bin/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            var fileSystem = new RecordingFileSystem(ArchitectureFileSystem.Real);
            var parseMs = new List<double>();
            var inventoryMs = new List<double>();

            for (var sample = 0; sample < SampleCount; sample++)
            {
                fileSystem.Requests.Clear();
                var stopwatch = Stopwatch.StartNew();
                _ = ArchitectureProjectFileParser.Parse(
                    fixture.ProjectPath, fileSystem, benchmarkWorkObserver: null);
                stopwatch.Stop();
                var parseElapsed = stopwatch.Elapsed.TotalMilliseconds;
                parseMs.Add(parseElapsed);
                var parseRequests = fileSystem.Requests.Count;

                fileSystem.Requests.Clear();
                stopwatch.Restart();
                using var inventory = new ArchitectureProjectSourceInventory(fileSystem, null, null);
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

    private static void WriteBuildStateLine(
        string shape,
        int constructedFiles,
        List<double> hashMs,
        List<double> manifestMs,
        List<long> allocated,
        FingerprintObservations fingerprint,
        ManifestObservations manifest)
    {
        TestContext.Out.WriteLine(
            $"shape=build-state; name={shape}; constructed_excluded_files={constructedFiles}; " +
            $"batch={BatchSize}; hash_ms_per_batch_median={Median(hashMs):F3}; " +
            $"manifest_ms_per_batch_median={Median(manifestMs):F3}; " +
            $"allocated_bytes_per_batch_median={Median(allocated)}; " +
            $"instrumented_dir_visits={FormatCount(fingerprint.Directories)}; " +
            $"instrumented_file_visits={FormatCount(fingerprint.Files)}; " +
            $"manifest_dir_visits={FormatCount(manifest.Directories)}; " +
            $"manifest_file_visits={FormatCount(manifest.Files)}; " +
            $"fingerprint={fingerprint.Digest}; manifest_digest={manifest.Digest}; " +
            $"eligibility={manifest.Eligibility}; " +
            $"ineligibility_reasons=[{string.Join('|', manifest.Reasons)}]; " +
            $"inputs=[{string.Join(';', manifest.Inputs)}]");
    }

    private static string FormatCount(long value)
    {
        return value < 0 ? "not-measured" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static FingerprintObservations MeasureFingerprint(string projectPath, string root)
    {
        var method = typeof(BuildStateCanonicalHasher).GetMethod(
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
        var result = (string)method.Invoke(
            null,
            [projectPath, root, (Action<string>)(_ => directories++), (Action<string>)(_ => files++), CancellationToken.None])!;
        return new FingerprintObservations(result, directories, files);
    }

    private static ManifestObservations MeasureManifest(string projectPath, string root)
    {
        var method = typeof(EvaluatedBuildInputManifestCollector).GetMethod(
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
            var manifest = EvaluatedBuildInputManifestCollector.Collect(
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
        var root = new ArchitectureRepositoryRootResolver().Resolve();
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
        var sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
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

    private sealed class Fixture : IDisposable
    {
        public Fixture(string name)
        {
            Root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-eval-" + name + "-" + Guid.NewGuid().ToString("N"));
            ProjectDirectory = Path.Combine(Root, "src", "Fixture");
            Directory.CreateDirectory(ProjectDirectory);
            ProjectPath = Path.Combine(ProjectDirectory, "Fixture.csproj");
            Write("Fixture.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>" +
                "<AssemblyName>Fixture</AssemblyName><TargetFramework>net10.0</TargetFramework>" +
                "</PropertyGroup></Project>");
            Write("Class1.cs", "namespace Fixture; public class C {} ");
        }

        public string Root { get; }
        public string ProjectDirectory { get; }
        public string ProjectPath { get; }

        public void Write(string relativePath, string content)
        {
            var full = Path.Combine(ProjectDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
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
