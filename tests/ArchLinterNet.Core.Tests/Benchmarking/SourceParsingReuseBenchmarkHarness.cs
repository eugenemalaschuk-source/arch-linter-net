using System.Diagnostics;
using System.Runtime.InteropServices;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Resolution;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

// Issue #1132 hardware-sensitive before/after evidence. The harness intentionally uses only the
// work counters and file-system seams that already existed before the change, so the same file can
// be compiled into the pre-change revision and the candidate revision. Friend-assembly parsing has
// no dedicated pre-change counter; every friend parse is preceded by exactly one ReadAllText, so
// the counting file system's '.cs' read total is the faithful parse proxy for that phase.
[TestFixture]
[NonParallelizable]
[Explicit("Issue #1132 hardware-sensitive before/after evidence; measures discovery source preparation.")]
[Category("Benchmark")]
public sealed class SourceParsingReuseBenchmarkHarness
{
    private const int SampleCount = 3;

    [Test]
    [CancelAfter(300_000)]
    public void MeasureDiscoverySourcePreparation()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        TestContext.Out.WriteLine($"revision={ReadRevision(repositoryRoot)}");
        TestContext.Out.WriteLine($"runtime={RuntimeInformation.FrameworkDescription}");
        TestContext.Out.WriteLine($"os={RuntimeInformation.OSDescription}");
        TestContext.Out.WriteLine($"processors={Environment.ProcessorCount}; gc_server={System.Runtime.GCSettings.IsServerGC}");
        TestContext.Out.WriteLine(
            "shape: D=project directories; P=projects per directory; F=source files per directory; " +
            "each directory owns one AssemblyInfo.cs with [assembly: InternalsVisibleTo]; " +
            "resolve_assembly_outputs=true; strict discovery only.");

        foreach (Shape shape in new[]
                 {
                     new Shape("shared-root-p1-f8", 1, 1, 8),
                     new Shape("shared-root-p10-f200", 1, 10, 200),
                     new Shape("shared-root-p10-f10000", 1, 10, 10000),
                     new Shape("distinct-roots-p10-f20", 10, 1, 20),
                 })
        {
            MeasureShape(shape);
        }
    }

    // Post-change companion to the #1130 harness: the same discovery text is now reused by
    // declared-type facts and method-body inventory inside one run. All counters are deterministic
    // except the labelled wall-clock/allocation samples.
    [Test]
    [CancelAfter(300_000)]
    public void MeasureAnalysisSourceReuse()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        TestContext.Out.WriteLine($"revision={ReadRevision(repositoryRoot)}");
        TestContext.Out.WriteLine($"runtime={RuntimeInformation.FrameworkDescription}");
        TestContext.Out.WriteLine($"os={RuntimeInformation.OSDescription}");
        TestContext.Out.WriteLine(
            "shape: one project at the repository root; 32 source files; one layer; " +
            "resolve_assembly_outputs=false; discovery then source facts then method-body inventory.");

        string root = Path.Combine(Path.GetTempPath(), "arch-linter-source-reuse-eval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile(
                typeof(SourceParsingReuseBenchmarkHarness).Assembly.GetName().Name!));
            File.WriteAllText(
                Path.Combine(root, "AssemblyInfo.cs"),
                "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Reuse.Friend\")]");
            for (int index = 1; index <= 32; index++)
            {
                File.WriteAllText(
                    Path.Combine(root, $"Type{index:00}.cs"),
                    $"namespace Sample.Space;\n\ninternal sealed class Type{index:00} {{ }}");
            }

            ArchitectureContractDocument document = new()
            {
                Analysis = new ArchitectureAnalysisConfiguration { Projects = ["Sample.csproj"] },
            };
            BenchmarkWorkObserver observer = new();
            using ArchitectureSourceTextCache cache = new();
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService().ResolveAndApply(
                document, root, resolveAssemblyOutputs: false, observer, cache, CancellationToken.None);

            ArchitectureAnalysisContext context = new(
                root, [typeof(SourceParsingReuseBenchmarkHarness).Assembly], [], [], projectDiscovery: discovery)
            {
                SourceTextCache = cache,
                BenchmarkWorkObserver = observer,
            };

            try
            {
                long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                long peakHeap = GC.GetTotalMemory(forceFullCollection: false);
                ArchitectureAnalysisSession session = new(context, document, null, false, null);
                _ = session.SourceFileFactIndex.AllFacts;
                peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(forceFullCollection: false));
                session.MethodBodyPreparationCache.Prepare(
                    root,
                    new ArchitectureLayer { Namespace = "Sample.Space" },
                    ["."],
                    preprocessorSymbols: null,
                    projectDiscovery: null,
                    buildConfiguration: "Debug",
                    CancellationToken.None,
                    observer);
                peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(forceFullCollection: false));
                long allocated = Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);

                TestContext.Out.WriteLine(
                    $"shape=analysis-reuse; friend_reads={observer.FriendAssemblySourceFileReads}; " +
                    $"friend_parses={observer.FriendAssemblySourceFileParses}; " +
                    $"source_fact_reads={observer.SourceFactSourceFileReads}; " +
                    $"source_fact_parses={observer.SourceFactFileParses}; " +
                    $"method_body_reads={observer.MethodBodySourceFileReads}; " +
                    $"method_body_parses={observer.MethodBodySyntaxTreeParseCalls}; " +
                    $"cache_hits={observer.SourceTextCacheHits}; cache_misses={observer.SourceTextCacheMisses}; " +
                    $"retained_chars={cache.RetainedCharacters}; retained_entries={cache.RetainedEntries}; " +
                    $"sampled_peak_bytes={peakHeap}; allocated_bytes={allocated}");
            }
            finally
            {
                context.Dispose();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Large shared-root shape with the production source-text cache enabled. The discovery-only
    // shape above isolates the inventory; this one measures the wired run path.
    [Test]
    [CancelAfter(300_000)]
    public void MeasureSharedRootWithProductionCache()
    {
        using var fixture = SourcePreparationFixture.Create(
            new Shape("shared-root-p10-f10000-cached", 1, 10, 10000));
        BenchmarkWorkObserver observer = new();
        using ArchitectureSourceTextCache cache = new();
        ArchitectureProjectDiscoveryService service = new();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        using HeapPeakSampler peakSampler = new();
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        ProjectDiscoveryResult discovery = service.ResolveAndApply(
            fixture.CreateDocument(), fixture.RepositoryRoot, resolveAssemblyOutputs: true,
            observer, cache, CancellationToken.None);
        long peakHeap = peakSampler.Peak;
        long allocated = Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
        long heapAfter = GC.GetTotalMemory(forceFullCollection: true);

        TestContext.Out.WriteLine(
            $"shape=shared-root-with-cache; files=10000; projects=10; " +
            $"friend_reads={observer.FriendAssemblySourceFileReads}; " +
            $"friend_parses={observer.FriendAssemblySourceFileParses}; " +
            $"verification_reads={observer.FriendAssemblySourceVerificationReads}; " +
            $"cache_hits={observer.SourceTextCacheHits}; cache_misses={observer.SourceTextCacheMisses}; " +
            $"retained_chars={cache.RetainedCharacters}; retained_entries={cache.RetainedEntries}; " +
            $"sampled_peak_bytes={peakHeap}; allocated_bytes={allocated}; " +
            $"retained_heap_delta_bytes={Math.Max(0, heapAfter - heapBefore)}; " +
            $"discovered_projects={discovery.DiscoveredProjects.Count}; " +
            $"friend_assemblies={discovery.DiscoveredProjects.Sum(project => project.FriendAssemblies.Count)}; " +
            $"diagnostics={discovery.Diagnostics.Count}");
    }

    // Full wired pipeline on a large shared root: discovery -> source facts -> method-body
    // preparation, all in one run with the production cache.
    [Test]
    [CancelAfter(600_000)]
    public void MeasureFullPipelineWithCache()
    {
        const int FileCount = 9000;
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-full-pipeline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string assemblyName = typeof(SourceParsingReuseBenchmarkHarness).Assembly.GetName().Name!;
            for (int projectIndex = 1; projectIndex <= 10; projectIndex++)
            {
                File.WriteAllText(Path.Combine(root, $"Project{projectIndex:00}.csproj"), ProjectFile(assemblyName));
            }

            File.WriteAllText(
                Path.Combine(root, "AssemblyInfo.cs"),
                "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Full.Pipeline.Friend\")]");
            for (int index = 1; index <= FileCount; index++)
            {
                File.WriteAllText(
                    Path.Combine(root, $"Type{index:0000}.cs"),
                    $"namespace Sample.Space;\n\ninternal sealed class Type{index:0000} {{ public void Target() {{ }} }}");
            }

            ArchitectureContractDocument document = new()
            {
                Analysis = new ArchitectureAnalysisConfiguration
                {
                    Projects = Enumerable.Range(1, 10).Select(index => $"Project{index:00}.csproj").ToList(),
                },
            };
            BenchmarkWorkObserver observer = new();
            using ArchitectureSourceTextCache cache = new();
            long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
            using HeapPeakSampler peakSampler = new();
            long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService().ResolveAndApply(
                document, root, resolveAssemblyOutputs: false, observer, cache, CancellationToken.None);
            long discoveryFriendReads = observer.FriendAssemblySourceFileReads;
            long discoveryVerificationReads = observer.FriendAssemblySourceVerificationReads;
            long discoveryMisses = observer.SourceTextCacheMisses;

            ArchitectureAnalysisContext context = new(
                root, [typeof(SourceParsingReuseBenchmarkHarness).Assembly], [], [], projectDiscovery: discovery)
            {
                SourceTextCache = cache,
                BenchmarkWorkObserver = observer,
            };

            try
            {
                ArchitectureAnalysisSession session = new(context, document, null, false, null);
                int factCount = session.SourceFileFactIndex.AllFacts.Count;
                long factReads = observer.SourceFactSourceFileReads;
                long hitsAfterFacts = observer.SourceTextCacheHits;
                session.MethodBodyPreparationCache.Prepare(
                    root,
                    new ArchitectureLayer { Namespace = "Sample.Space" },
                    ["."],
                    preprocessorSymbols: null,
                    projectDiscovery: null,
                    buildConfiguration: "Debug",
                    CancellationToken.None,
                    observer);
                long allocated = Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
                long heapAfter = GC.GetTotalMemory(forceFullCollection: true);

                TestContext.Out.WriteLine(
                    $"shape=full-pipeline; files={FileCount}; projects=10; " +
                    $"discovery_friend_reads={discoveryFriendReads}; " +
                    $"discovery_verification_reads={discoveryVerificationReads}; " +
                    $"discovery_cache_misses={discoveryMisses}; " +
                    $"source_fact_reads={factReads}; hits_after_facts={hitsAfterFacts}; " +
                    $"source_fact_parses={observer.SourceFactFileParses}; " +
                    $"method_body_reads={observer.MethodBodySourceFileReads}; " +
                    $"method_body_parses={observer.MethodBodySyntaxTreeParseCalls}; " +
                    $"cache_hits={observer.SourceTextCacheHits}; cache_misses={observer.SourceTextCacheMisses}; " +
                    $"retained_chars={cache.RetainedCharacters}; retained_entries={cache.RetainedEntries}; " +
                    $"sampled_peak_bytes={peakSampler.Peak}; allocated_bytes={allocated}; " +
                    $"retained_heap_delta_bytes={Math.Max(0, heapAfter - heapBefore)}; " +
                    $"declared_type_facts={factCount}; friend_assemblies=" +
                    $"{discovery.DiscoveredProjects.Sum(project => project.FriendAssemblies.Count)}");

                ArchitectureAnalysisContext baselineContext = new(
                    root, [typeof(SourceParsingReuseBenchmarkHarness).Assembly], [], [], projectDiscovery: discovery)
                {
                    BenchmarkWorkObserver = null,
                };
                try
                {
                    ArchitectureAnalysisSession baselineSession = new(baselineContext, document, null, false, null);
                    int baselineFactCount = baselineSession.SourceFileFactIndex.AllFacts.Count;
                    DeclarationSnapshot[] cachedDeclarations = session.SourceFileFactIndex.SourceDeclarations
                        .Select(declaration => new DeclarationSnapshot(
                            declaration.AssemblyName,
                            declaration.FullTypeName,
                            declaration.TypeKind,
                            declaration.IsPartial,
                            declaration.IsAbstract,
                            declaration.SourceFilePath.Replace('\\', '/'),
                            declaration.SourceLine))
                        .OrderBy(item => item.FullTypeName)
                        .ThenBy(item => item.SourcePath)
                        .ToArray();
                    DeclarationSnapshot[] baselineDeclarations = baselineSession.SourceFileFactIndex.SourceDeclarations
                        .Select(declaration => new DeclarationSnapshot(
                            declaration.AssemblyName,
                            declaration.FullTypeName,
                            declaration.TypeKind,
                            declaration.IsPartial,
                            declaration.IsAbstract,
                            declaration.SourceFilePath.Replace('\\', '/'),
                            declaration.SourceLine))
                        .OrderBy(item => item.FullTypeName)
                        .ThenBy(item => item.SourcePath)
                        .ToArray();

                    Assert.That(baselineFactCount, Is.EqualTo(factCount));
                    Assert.That(baselineDeclarations, Is.EqualTo(cachedDeclarations));
                    Assert.That(cachedDeclarations.Length, Is.EqualTo(FileCount),
                        "Every generated source declaration must be present in the cached session.");
                    Assert.That(cachedDeclarations.Select(item => item.SourcePath).Distinct().Count(),
                        Is.EqualTo(FileCount));
                    Assert.That(cachedDeclarations.Select(item => item.AssemblyName).Distinct().Count(),
                        Is.EqualTo(1));
                    Assert.That(cachedDeclarations.Any(item => item.TypeKind == ArchitectureTypeKind.Class),
                        Is.True);
                    Assert.That(cachedDeclarations.Any(item => item.IsPartial || item.IsAbstract),
                        Is.False);
                    Assert.That(cachedDeclarations.Min(item => item.SourceLine), Is.EqualTo(3));
                    TestContext.Out.WriteLine(
                        $"shape=full-pipeline-parity; baseline_declared_type_facts={baselineFactCount}; " +
                        $"matched_source_declarations={cachedDeclarations.Length}");
                }
                finally
                {
                    baselineContext.Dispose();
                }
            }
            finally
            {
                context.Dispose();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // FIFO eviction under a budget smaller than the repository: correctness is unchanged, only
    // reuse is lost. The counters make that trade-off explicit.
    [Test]
    [CancelAfter(300_000)]
    public void MeasureOverBudgetCache()
    {
        using var fixture = SourcePreparationFixture.Create(
            new Shape("over-budget", Directories: 1, ProjectsPerDirectory: 1, SourceFilesPerDirectory: 200));
        BenchmarkWorkObserver observer = new();
        using ArchitectureSourceTextCache cache = new(maxRetainedCharacters: 2048, maxEntries: 4);

        new ArchitectureProjectDiscoveryService().ResolveAndApply(
            fixture.CreateDocument(), fixture.RepositoryRoot, resolveAssemblyOutputs: true,
            observer, cache, CancellationToken.None);
        long discoveryReads = observer.FriendAssemblySourceFileReads;

        foreach (string file in Directory.EnumerateFiles(fixture.RepositoryRoot, "*.cs", SearchOption.AllDirectories))
        {
            cache.GetOrRead(file, observer);
        }

        TestContext.Out.WriteLine(
            $"shape=over-budget-cache; files=201; discovery_reads={discoveryReads}; " +
            $"cache_hits={observer.SourceTextCacheHits}; cache_misses={observer.SourceTextCacheMisses}; " +
            $"retained_chars={cache.RetainedCharacters}; retained_entries={cache.RetainedEntries}; " +
            $"budget_chars=2048; budget_entries=4");
    }

    // Evidence for the rejected alternative: retaining every syntax tree for the whole run costs
    // substantially more live heap than retaining only the source text those trees were built from.
    [Test]
    [CancelAfter(300_000)]
    public void MeasureRetainedRepresentationCost()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-representation-eval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const int FileCount = 200;
            List<string> paths = new(FileCount);
            string line = new('x', 900);
            for (int index = 1; index <= FileCount; index++)
            {
                string path = Path.Combine(root, $"Type{index:000}.cs");
                File.WriteAllText(path, $"namespace Sample.Space; // {line}\ninternal sealed class Type{index:000} {{ }}");
                paths.Add(path);
            }

            long textBytes = MeasureRetained(() => paths.Select(File.ReadAllText).ToArray());
            long syntaxTreeBytes = MeasureRetained(
                () => paths.Select(path =>
                {
                    Microsoft.CodeAnalysis.SyntaxTree tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
                    _ = tree.GetCompilationUnitRoot();
                    return tree;
                }).ToArray());

            TestContext.Out.WriteLine(
                $"shape=retained-representation; files={FileCount}; " +
                $"text_retained_bytes={textBytes}; syntax_tree_retained_bytes={syntaxTreeBytes}; " +
                $"syntax_tree_to_text_ratio={(textBytes == 0 ? -1 : (decimal)syntaxTreeBytes / textBytes):F2}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static long MeasureRetained(Func<object> retain)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetTotalMemory(forceFullCollection: true);
        object holder = retain();
        long after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(holder);
        return Math.Max(0, after - before);
    }

    // Polls the managed heap during a measured operation; the label "sampled" is deliberate.
    private sealed class HeapPeakSampler : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _sampler;
        private long _peak;

        public HeapPeakSampler()
        {
            _peak = GC.GetTotalMemory(forceFullCollection: false);
            _sampler = Task.Run(() =>
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    long observed = GC.GetTotalMemory(forceFullCollection: false);
                    long current = Interlocked.Read(ref _peak);
                    while (observed > current)
                    {
                        long seen = Interlocked.CompareExchange(ref _peak, observed, current);
                        if (seen == current) break;
                        current = seen;
                    }

                    Thread.Sleep(5);
                }
            });
        }

        public long Peak
        {
            get
            {
                long observed = GC.GetTotalMemory(forceFullCollection: false);
                long current = Interlocked.Read(ref _peak);
                return Math.Max(observed, current);
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _sampler.Wait(TimeSpan.FromSeconds(5));
            _cancellation.Dispose();
        }
    }

    private static string ProjectFile(string assemblyName)
    {
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
              </PropertyGroup>
            </Project>
            """;
    }

    private static void MeasureShape(Shape shape)
    {
        using var fixture = SourcePreparationFixture.Create(shape);
        ArchitectureContractDocument document = fixture.CreateDocument();

        // Prime JIT and the operating-system file cache outside the reported samples.
        MeasureOnce(document, fixture.RepositoryRoot);

        List<Sample> samples = new(SampleCount);
        for (int sampleOrdinal = 1; sampleOrdinal <= SampleCount; sampleOrdinal++)
        {
            samples.Add(MeasureOnce(document, fixture.RepositoryRoot));
        }

        TestContext.Out.WriteLine(
            $"shape={shape.Name}; directories={shape.Directories}; projects={shape.ProjectsPerDirectory * shape.Directories}; " +
            $"source_files_per_directory={shape.SourceFilesPerDirectory}; " +
            $"cs_reads_median={Median(samples, sample => sample.SourceReads)}; " +
            $"cs_enumerations_median={Median(samples, sample => sample.SourceEnumerations)}; " +
            $"write_time_stats_median={Median(samples, sample => sample.WriteTimeStats)}; " +
            $"verification_reads_median={Median(samples, sample => sample.VerificationReads)}; " +
            $"sampled_peak_bytes_median={Median(samples, sample => sample.PeakHeapBytes)}; " +
            $"project_file_parses={samples[0].ProjectFileParses}; " +
            $"discovered_projects={samples[0].DiscoveredProjects}; " +
            $"friend_assemblies={samples[0].FriendAssemblies}; " +
            $"wall_ms_median={Median(samples, sample => sample.WallMilliseconds):F2}; " +
            $"allocated_bytes_median={Median(samples, sample => sample.AllocatedBytes)}; " +
            $"retained_heap_delta_bytes_median={Median(samples, sample => sample.RetainedHeapBytes)}");
        foreach (Sample sample in samples)
        {
            TestContext.Out.WriteLine(
                $"  sample cs_reads={sample.SourceReads}; cs_enumerations={sample.SourceEnumerations}; " +
                $"write_time_stats={sample.WriteTimeStats}; verification_reads={sample.VerificationReads}; " +
                $"sampled_peak_bytes={sample.PeakHeapBytes}; wall_ms={sample.WallMilliseconds:F2}; " +
                $"allocated_bytes={sample.AllocatedBytes}; retained_heap_delta_bytes={sample.RetainedHeapBytes}");
        }
    }

    private static Sample MeasureOnce(ArchitectureContractDocument document, string repositoryRoot)
    {
        CountingFileSystem fileSystem = new();
        BenchmarkWorkObserver observer = new();
        ArchitectureProjectDiscoveryService service = new(fileSystem);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        using HeapPeakSampler peakSampler = new();
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        ProjectDiscoveryResult discovery = service.ResolveAndApply(
            document, repositoryRoot, resolveAssemblyOutputs: true, observer, CancellationToken.None);
        stopwatch.Stop();
        long peakHeap = peakSampler.Peak;
        long allocated = Math.Max(0, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
        long heapAfter = GC.GetTotalMemory(forceFullCollection: true);

        return new Sample(
            (decimal)stopwatch.Elapsed.TotalMilliseconds,
            allocated,
            Math.Max(0, heapAfter - heapBefore),
            peakHeap,
            observer.FriendAssemblySourceVerificationReads,
            fileSystem.SourceFileReads,
            fileSystem.SourceFileEnumerations,
            fileSystem.WriteTimeStats,
            observer.ProjectFileParses,
            discovery.DiscoveredProjects.Count,
            discovery.DiscoveredProjects.Sum(project => project.FriendAssemblies.Count));
    }

    private static decimal Median(IReadOnlyList<Sample> samples, Func<Sample, decimal> select)
    {
        return samples.Select(select).Order().ElementAt(samples.Count / 2);
    }

    private static long Median(IReadOnlyList<Sample> samples, Func<Sample, long> select)
    {
        return samples.Select(select).Order().ElementAt(samples.Count / 2);
    }

    private static string ReadRevision(string repositoryRoot)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("rev-parse");
        startInfo.ArgumentList.Add("HEAD");
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git.");
        string output = process.StandardOutput.ReadToEnd().Trim();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException(error);
        return $"{output}; working_tree_dirty={IsDirty(repositoryRoot)}";
    }

    private static bool IsDirty(string repositoryRoot)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("status");
        startInfo.ArgumentList.Add("--porcelain");
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git.");
        string output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd());
        return output.Length > 0;
    }

    private sealed record Shape(string Name, int Directories, int ProjectsPerDirectory, int SourceFilesPerDirectory);

    private sealed record DeclarationSnapshot(
        string AssemblyName,
        string FullTypeName,
        ArchitectureTypeKind TypeKind,
        bool IsPartial,
        bool IsAbstract,
        string SourcePath,
        int SourceLine);

    private sealed record Sample(
        decimal WallMilliseconds,
        long AllocatedBytes,
        long RetainedHeapBytes,
        long PeakHeapBytes,
        long VerificationReads,
        long SourceReads,
        long SourceEnumerations,
        long WriteTimeStats,
        long ProjectFileParses,
        int DiscoveredProjects,
        int FriendAssemblies);

    private sealed class CountingFileSystem : IArchitectureFileSystem
    {
        private readonly IArchitectureFileSystem _inner = ArchitectureFileSystem.Real;

        public long SourceFileReads;

        public long SourceFileEnumerations;

        public long WriteTimeStats;

        public bool FileExists(string path)
        {
            return _inner.FileExists(path);
        }

        public string ReadAllText(string path)
        {
            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref SourceFileReads);

            return _inner.ReadAllText(path);
        }

        public IEnumerable<string> ReadLines(string path)
        {
            return _inner.ReadLines(path);
        }

        public bool DirectoryExists(string path)
        {
            return _inner.DirectoryExists(path);
        }

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            if (string.Equals(searchPattern, "*.cs", StringComparison.Ordinal))
                Interlocked.Increment(ref SourceFileEnumerations);

            return _inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            return _inner.EnumerateDirectories(path, searchPattern, searchOption);
        }

        public DateTime GetLastWriteTimeUtc(string path)
        {
            Interlocked.Increment(ref WriteTimeStats);
            return _inner.GetLastWriteTimeUtc(path);
        }

        public string GetCurrentDirectory()
        {
            return _inner.GetCurrentDirectory();
        }
    }

    private sealed class SourcePreparationFixture : IDisposable
    {
        private SourcePreparationFixture(string repositoryRoot, IReadOnlyList<string> projectPaths)
        {
            RepositoryRoot = repositoryRoot;
            ProjectPaths = projectPaths;
        }

        public string RepositoryRoot { get; }

        private IReadOnlyList<string> ProjectPaths { get; }

        public static SourcePreparationFixture Create(Shape shape)
        {
            string root = Path.Combine(
                Path.GetTempPath(), $"arch-linter-source-preparation-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            List<string> projectPaths = new();
            try
            {
                for (int directoryIndex = 1; directoryIndex <= shape.Directories; directoryIndex++)
                {
                    string projectDirectory = shape.Directories == 1
                        ? root
                        : Path.Combine(root, "src", $"Group{directoryIndex:00}");
                    Directory.CreateDirectory(projectDirectory);
                    string sourceDirectory = Path.Combine(projectDirectory, "Source");
                    Directory.CreateDirectory(sourceDirectory);
                    File.WriteAllText(
                        Path.Combine(projectDirectory, "AssemblyInfo.cs"),
                        $"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend.Group{directoryIndex:00}\")]\n");

                    for (int fileIndex = 1; fileIndex <= shape.SourceFilesPerDirectory; fileIndex++)
                    {
                        File.WriteAllText(
                            Path.Combine(sourceDirectory, $"Type{fileIndex:000}.cs"),
                            $$"""
                            namespace Synthetic.Group{{directoryIndex:00}};

                            public sealed class Type{{fileIndex:000}}
                            {
                                public const string Identity = "group-{{directoryIndex:00}}-type-{{fileIndex:000}}";
                                public void Target() => System.Console.WriteLine(Identity);
                            }
                            """);
                    }

                    for (int projectIndex = 1; projectIndex <= shape.ProjectsPerDirectory; projectIndex++)
                    {
                        string assemblyName = $"Synthetic.Group{directoryIndex:00}.Project{projectIndex:00}";
                        string projectPath = Path.Combine(projectDirectory, $"{assemblyName}.csproj");
                        File.WriteAllText(projectPath, $"""
                            <Project Sdk="Microsoft.NET.Sdk">
                              <PropertyGroup>
                                <TargetFramework>net10.0</TargetFramework>
                                <AssemblyName>{assemblyName}</AssemblyName>
                              </PropertyGroup>
                            </Project>
                            """);
                        projectPaths.Add(projectPath);

                        string outputDirectory = Path.Combine(projectDirectory, "bin", "Debug", "net10.0");
                        Directory.CreateDirectory(outputDirectory);
                        File.WriteAllText(Path.Combine(outputDirectory, $"{assemblyName}.dll"), string.Empty);
                    }
                }

                // Outputs must be newer than every source and project file to pass the stale-output check.
                DateTime newer = DateTime.UtcNow.AddMinutes(1);
                foreach (string file in Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories))
                    File.SetLastWriteTimeUtc(file, newer);

                return new SourcePreparationFixture(root, projectPaths);
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        public ArchitectureContractDocument CreateDocument()
        {
            return new ArchitectureContractDocument
            {
                Analysis = new ArchitectureAnalysisConfiguration
                {
                    Projects = ProjectPaths.Select(path => Path.GetRelativePath(RepositoryRoot, path)).ToList(),
                },
            };
        }

        public void Dispose()
        {
            if (Directory.Exists(RepositoryRoot))
            {
                Directory.Delete(RepositoryRoot, recursive: true);
            }
        }
    }
}
