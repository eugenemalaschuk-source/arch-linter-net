using System.Diagnostics;
using System.Runtime.InteropServices;
using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

// Issue #1133 hardware-sensitive before/after evidence. This file uses only APIs that exist on the
// pre-change revision, so the same source can be compiled into a base worktree and the candidate
// tree. Deterministic counters (enumeration requests) are exact; wall/allocation samples are
// environment-labelled and are never presented as universal speedups.
[TestFixture]
[NonParallelizable]
[Explicit("Issue #1133 before/after evidence; measures excluded-subtree enumeration.")]
[Category("Benchmark")]
public sealed class DirectoryPruningBenchmarkHarness
{
    private const int SampleCount = 3;

    [Test]
    [CancelAfter(600_000)]
    public void MeasureBuildStateExcludedSubtree()
    {
        WriteEnvironment();
        TestContext.Out.WriteLine(
            "shape: one project; N=.cs files under a single top-level obj/Debug/Deep subtree; " +
            "one valid Class1.cs; hasher + manifest computed three times per shape.");

        foreach (int count in new[] { 8, 800, 8000 })
        {
            using Fixture fixture = new($"excluded-{count}");
            for (int index = 0; index < count; index++)
            {
                fixture.Write($"obj/Debug/Deep/Group{index / 100}/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            const int BatchSize = 10;
            List<double> hashMs = [];
            List<double> manifestMs = [];
            List<long> allocated = [];
            string digest = string.Empty;
            string inputs = string.Empty;

            for (int sample = 0; sample < SampleCount; sample++)
            {
                long beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
                Stopwatch stopwatch = Stopwatch.StartNew();
                for (int iteration = 0; iteration < BatchSize; iteration++)
                {
                    digest = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(
                        fixture.ProjectPath, fixture.Root, CancellationToken.None);
                }
                stopwatch.Stop();
                hashMs.Add(stopwatch.Elapsed.TotalMilliseconds);

                stopwatch.Restart();
                EvaluatedBuildInputManifestV1? manifest = null;
                for (int iteration = 0; iteration < BatchSize; iteration++)
                {
                    manifest = EvaluatedBuildInputManifestCollector.Collect(
                        fixture.ProjectPath, fixture.Root, configuration: null, targetFramework: null,
                        platform: null, runtimeIdentifier: null, CancellationToken.None);
                }
                stopwatch.Stop();
                manifestMs.Add(stopwatch.Elapsed.TotalMilliseconds);
                inputs = string.Join(';', manifest!.Inputs);
                allocated.Add(Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated));
            }

            TestContext.Out.WriteLine(
                $"shape=build-state; excluded_files={count}; expected_base_visits={count + 2}; " +
                $"batch={BatchSize}; hash_ms_per_batch_median={Median(hashMs):F3}; " +
                $"manifest_ms_per_batch_median={Median(manifestMs):F3}; " +
                $"allocated_bytes_per_batch_median={Median(allocated)}; digest={digest}; " +
                $"eligibility_inputs={inputs}");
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
                fixture.Write($"src/Feature/bin/File{index:0000}.cs",
                    $"namespace Excluded; public class E{index} {{}}");
            }

            RecordingFileSystem fileSystem = new(ArchitectureFileSystem.Real);
            List<double> parseMs = [];
            List<double> inventoryMs = [];

            for (int sample = 0; sample < SampleCount; sample++)
            {
                fileSystem.Requests.Clear();
                Stopwatch stopwatch = Stopwatch.StartNew();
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
            using Process process = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD")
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
            string full = Path.Combine(ProjectDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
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

        public bool FileExists(string path) => inner.FileExists(path);
        public string ReadAllText(string path) => inner.ReadAllText(path);
        public IEnumerable<string> ReadLines(string path) => inner.ReadLines(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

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

        public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);
        public string GetCurrentDirectory() => inner.GetCurrentDirectory();
    }
}
