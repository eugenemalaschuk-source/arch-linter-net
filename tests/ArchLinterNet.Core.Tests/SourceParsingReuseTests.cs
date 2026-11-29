using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Scanning;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Deterministic work/semantic assertions for issue #1132. Timing and allocation evidence lives in
// Benchmarking/SourceParsingReuseBenchmarkHarness.cs; these tests never depend on wall-clock time.
[TestFixture]
public sealed class SourceParsingReuseTests
{
    // Absolute and platform-neutral: Path.GetFullPath must round-trip the paths stored in the
    // in-memory file system on Windows as well as on Unix.
    private static readonly string _repositoryRoot =
        Path.Combine(Path.GetTempPath(), "arch-linter-source-reuse-fixture");

    [Test]
    public void SharedProjectDirectory_ParsesSourceOnceAndReportsCompleteFriendsForEveryProject()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        AddFile(fileSystem, $"{_repositoryRoot}/AssemblyInfo.cs", FriendSource("Shared.Friend"));
        for (int index = 1; index <= 3; index++)
        {
            AddFile(fileSystem, $"{_repositoryRoot}/Type{index}.cs", $"namespace Shared; public class Type{index} {{ }}");
        }

        foreach (string name in new[] { "First", "Second", "Third" })
        {
            AddFile(fileSystem, $"{_repositoryRoot}/{name}.csproj", ProjectFile(name));
        }

        // Only the first project carries a project-level friend declaration.
        AddFile(fileSystem,
            $"{_repositoryRoot}/First.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><AssemblyName>First</AssemblyName></PropertyGroup>
              <ItemGroup><InternalsVisibleTo Include="Project.Friend" /></ItemGroup>
            </Project>
            """);

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "First.csproj", "Second.csproj", "Third.csproj");

        Assert.That(observer.FriendAssemblySourceDirectoriesEnumerated, Is.EqualTo(1));
        Assert.That(observer.FriendAssemblySourceFilesEnumerated, Is.EqualTo(4));
        Assert.That(observer.FriendAssemblySourceFileReads, Is.EqualTo(4));
        Assert.That(observer.FriendAssemblySourceFileParses, Is.EqualTo(4));
        Assert.That(discovery.DiscoveredProjects, Has.Count.EqualTo(3));

        foreach (ArchitectureDiscoveredProject project in discovery.DiscoveredProjects)
        {
            string[] friends = project.FriendAssemblies.Select(friend => friend.AssemblyName).ToArray();
            Assert.That(friends, Does.Contain("Shared.Friend"), $"{project.AssemblyName} must keep source friends");
            Assert.That(friends.Contains("Project.Friend"), Is.EqualTo(project.AssemblyName == "First"));
        }
    }

    [Test]
    public void DistinctProjectDirectories_ParseEachDirectoryOnce()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        foreach (string directory in new[] { "First", "Second" })
        {
            fileSystem.AddDirectory($"{_repositoryRoot}/{directory}");
            AddFile(fileSystem, $"{_repositoryRoot}/{directory}/{directory}.csproj", ProjectFile(directory));
            AddFile(fileSystem, $"{_repositoryRoot}/{directory}/AssemblyInfo.cs", FriendSource($"{directory}.Friend"));
            AddFile(fileSystem, $"{_repositoryRoot}/{directory}/Type.cs", $"namespace {directory}; public class Type {{ }}");
        }

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "First/First.csproj", "Second/Second.csproj");

        Assert.That(observer.FriendAssemblySourceDirectoriesEnumerated, Is.EqualTo(2));
        Assert.That(observer.FriendAssemblySourceFileReads, Is.EqualTo(4));
        Assert.That(observer.FriendAssemblySourceFileParses, Is.EqualTo(4));
        Assert.That(discovery.DiscoveredProjects.Select(project =>
                project.FriendAssemblies.Single().AssemblyName),
            Is.EquivalentTo(new[] { "First.Friend", "Second.Friend" }));
    }

    [Test]
    public void NestedProjectDirectories_KeepEachProjectsFullSubtreeFriends()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        fileSystem.AddDirectory($"{_repositoryRoot}/src");
        AddFile(fileSystem, $"{_repositoryRoot}/Root.csproj", ProjectFile("Root"));
        AddFile(fileSystem, $"{_repositoryRoot}/src/Child.csproj", ProjectFile("Child"));
        AddFile(fileSystem, $"{_repositoryRoot}/AssemblyInfo.cs", FriendSource("Root.Friend"));
        AddFile(fileSystem, $"{_repositoryRoot}/src/ChildInfo.cs", FriendSource("Child.Friend"));

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "Root.csproj", "src/Child.csproj");

        ArchitectureDiscoveredProject root = discovery.DiscoveredProjects.Single(project => project.AssemblyName == "Root");
        ArchitectureDiscoveredProject child = discovery.DiscoveredProjects.Single(project => project.AssemblyName == "Child");
        Assert.That(root.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EquivalentTo(new[] { "Root.Friend", "Child.Friend" }));
        Assert.That(child.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(new[] { "Child.Friend" }));
    }

    [Test]
    public void DefaultFriendParsingAndConditionalSourceFacts_KeepDistinctParseOptions()
    {
        const string ConditionalSource = """
            #if CUSTOM_SYMBOL
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Conditional.Friend")]
            namespace Conditional; public sealed class ConditionalType { }
            #else
            namespace Conditional; public sealed class DefaultType { }
            #endif
            """;

        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        AddFile(fileSystem, $"{_repositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        AddFile(fileSystem, $"{_repositoryRoot}/Conditional.cs", ConditionalSource);

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "Sample.csproj");
        Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies, Is.Empty,
            "Friend discovery uses default options and must not activate a condition set symbol.");
        Assert.That(observer.FriendAssemblySourceFileParses, Is.EqualTo(1));

        var withSymbol = ArchitectureDeclaredTypeParser.ParseSourceText(ConditionalSource, ["CUSTOM_SYMBOL"], observer);
        var withoutSymbol = ArchitectureDeclaredTypeParser.ParseSourceText(ConditionalSource, null, observer);
        Assert.That(withSymbol.Select(type => type.FullTypeName), Does.Contain("Conditional.ConditionalType"));
        Assert.That(withoutSymbol.Select(type => type.FullTypeName), Does.Contain("Conditional.DefaultType"));
        Assert.That(observer.SourceFactFileParses, Is.EqualTo(2));
    }

    [Test]
    public void UnreadableFriendSource_StillSurfacesTheProjectDiagnostic()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        AddFile(inner, $"{_repositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        AddFile(inner, $"{_repositoryRoot}/AssemblyInfo.cs", FriendSource("Broken.Friend"));
        UnreadableSourceFileSystem fileSystem = new(inner, $"{_repositoryRoot}/AssemblyInfo.cs");

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "Sample.csproj");

        Assert.That(discovery.DiscoveredProjects, Is.Empty);
        Assert.That(discovery.Diagnostics.Select(diagnostic => diagnostic.Kind),
            Has.Some.EqualTo("unparsable project file"));
        Assert.That(observer.ProjectFileParses, Is.Zero,
            "Source preparation failed before the project file itself was parsed.");
    }

    [Test]
    public void NewRunWithNewCache_ObservesChangedSourceInsteadOfStaleText()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        AddFile(fileSystem, $"{_repositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        string assemblyInfoPath = $"{_repositoryRoot}/AssemblyInfo.cs";
        AddFile(fileSystem, assemblyInfoPath, FriendSource("First.Friend"));

        using ArchitectureSourceTextCache firstRunCache = new(fileSystem);
        BenchmarkWorkObserver firstObserver = new();
        Discover(fileSystem, firstObserver, firstRunCache, "Sample.csproj");
        Assert.That(ReadFriends(fileSystem, firstRunCache), Is.EqualTo(new[] { "First.Friend" }));

        AddFile(fileSystem, assemblyInfoPath, FriendSource("Second.Friend"));

        using ArchitectureSourceTextCache secondRunCache = new(fileSystem);
        BenchmarkWorkObserver secondObserver = new();
        Discover(fileSystem, secondObserver, secondRunCache, "Sample.csproj");
        Assert.That(ReadFriends(fileSystem, secondRunCache), Is.EqualTo(new[] { "Second.Friend" }));
        Assert.That(secondObserver.FriendAssemblySourceFileReads, Is.EqualTo(1));
    }

    [Test]
    public void SourceTextCache_EnforcesCharacterBudgetAndReleasesOnDispose()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-text-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string first = Path.Combine(root, "First.cs");
            string second = Path.Combine(root, "Second.cs");
            string third = Path.Combine(root, "Third.cs");
            File.WriteAllText(first, "0123456789");
            File.WriteAllText(second, "abcdefghij");
            File.WriteAllText(third, "ABCDEFGHIJ");

            using (ArchitectureSourceTextCache cache = new(maxRetainedCharacters: 20))
            {
                Assert.That(cache.GetOrRead(first), Is.EqualTo("0123456789"));
                Assert.That(cache.GetOrRead(second), Is.EqualTo("abcdefghij"));
                Assert.That(cache.GetOrRead(third), Is.EqualTo("ABCDEFGHIJ"));
                Assert.That(cache.RetainedCharacters, Is.LessThanOrEqualTo(20));
                Assert.That(cache.TryGet(first, out _), Is.False, "The oldest entry must be evicted within the budget.");
                Assert.That(cache.TryGet(third, out string? retained), Is.True);
                Assert.That(retained, Is.EqualTo("ABCDEFGHIJ"));
            }

            using ArchitectureSourceTextCache oversized = new(maxRetainedCharacters: 5);
            Assert.That(oversized.GetOrRead(first), Is.EqualTo("0123456789"));
            Assert.That(oversized.RetainedCharacters, Is.Zero,
                "A single file larger than the budget must not be retained.");

            using ArchitectureSourceTextCache entryCapped = new(maxRetainedCharacters: 1000, maxEntries: 2);
            entryCapped.GetOrRead(first);
            entryCapped.GetOrRead(second);
            entryCapped.GetOrRead(third);
            Assert.That(entryCapped.RetainedEntries, Is.EqualTo(2));
            Assert.That(entryCapped.TryGet(first, out _), Is.False,
                "The entry cap must bound metadata even for empty files.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void ChangedSourceWithinRun_InvalidatesCachedText()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-text-invalidate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "Type.cs");
            DateTime firstWriteTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(path, "first");
            File.SetLastWriteTimeUtc(path, firstWriteTime);

            using ArchitectureSourceTextCache cache = new();
            BenchmarkWorkObserver observer = new();
            Assert.That(cache.GetOrRead(path, observer), Is.EqualTo("first"));

            File.WriteAllText(path, "second");
            File.SetLastWriteTimeUtc(path, firstWriteTime.AddMinutes(1));
            Assert.That(cache.GetOrRead(path, observer), Is.EqualTo("second"));
            Assert.That(observer.SourceTextCacheHits, Is.Zero);
            Assert.That(observer.SourceTextCacheMisses, Is.EqualTo(2));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void RunScopedCache_SharesDiscoveryTextWithSourceFactsAndMethodBody()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-source-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Sample.csproj"),
                ProjectFile(typeof(SourceParsingReuseTests).Assembly.GetName().Name!));
            File.WriteAllText(Path.Combine(root, "AssemblyInfo.cs"), FriendSource("Reuse.Friend"));
            File.WriteAllText(
                Path.Combine(root, "ReusedSampleType.cs"),
                """
                namespace Sample.Space;

                internal sealed class ReusedSampleType
                {
                    public void Target() => System.Console.WriteLine("target");
                }
                """);

            ArchitectureContractDocument document = CreateDocument("Sample.csproj");
            BenchmarkWorkObserver observer = new();
            using ArchitectureSourceTextCache cache = new();
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService().ResolveAndApply(
                document, root, resolveAssemblyOutputs: false, observer, cache, CancellationToken.None);

            ArchitectureAnalysisContext context = new(
                root, [typeof(SourceParsingReuseTests).Assembly], [], [], projectDiscovery: discovery)
            {
                SourceTextCache = cache,
                BenchmarkWorkObserver = observer,
            };

            try
            {
                ArchitectureAnalysisSession session = new(context, document, null, false, null);
                Assert.That(session.SourceFileFactIndex.AllFacts, Is.Not.Empty);
                Assert.That(observer.SourceFactSourceFileReads, Is.Zero,
                    "Declared-type facts must reuse the text discovery already read.");
                Assert.That(observer.SourceFactFileParses, Is.GreaterThan(0));

                ArchitectureLayer layer = new() { Namespace = "Sample.Space" };
                ArchitectureMethodBodyPreparation preparation = session.MethodBodyPreparationCache.Prepare(
                    root,
                    layer,
                    ["."],
                    preprocessorSymbols: null,
                    projectDiscovery: null,
                    buildConfiguration: "Debug",
                    CancellationToken.None,
                    observer);

                Assert.That(preparation.SourceFilePaths, Is.Not.Empty);
                Assert.That(observer.MethodBodySourceFileReads, Is.Zero,
                    "Method-body inventory must reuse the same run-scoped text.");
                Assert.That(observer.MethodBodySyntaxTreeParseCalls, Is.GreaterThan(0));
                Assert.That(observer.SourceTextCacheHits, Is.GreaterThan(0));
                Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies.Select(friend => friend.AssemblyName),
                    Does.Contain("Reuse.Friend"));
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

    [TestCase("lf", "namespace Sample.Space;\npublic class C { }")]
    [TestCase("crlf", "namespace Sample.Space;\r\npublic class C { }")]
    [TestCase("cr", "namespace Sample.Space;\rpublic class C { }")]
    [TestCase("extra-spaces", "namespace   Sample.Space;\npublic class C { }")]
    [TestCase("same-line", "namespace Sample.Space; public class C { }")]
    [TestCase("block", "namespace Sample.Space { public class C { } }")]
    public void NamespaceDetection_IsEquivalentWithAndWithoutSharedText(string caseName, string source)
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-namespace-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "src"));
        try
        {
            File.WriteAllText(Path.Combine(root, "src", "Type.cs"), source);
            ArchitectureLayer layer = new() { Namespace = "Sample.Space" };

            IReadOnlyList<string> direct = ArchitectureSourceScanner.FindMatchingSourceFileInputs(
                    root, layer, ["src"], ArchitectureFileSystem.Real, CancellationToken.None, null, null)
                .Select(file => System.IO.Path.GetFileName(file.Path)).ToArray();
            using ArchitectureSourceTextCache cache = new();
            IReadOnlyList<string> cached = ArchitectureSourceScanner.FindMatchingSourceFileInputs(
                    root, layer, ["src"], ArchitectureFileSystem.Real, CancellationToken.None, null, cache)
                .Select(file => System.IO.Path.GetFileName(file.Path)).ToArray();

            Assert.That(cached, Is.EqualTo(direct), caseName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void CaseSensitiveDirectories_KeepIndependentInventories()
    {
        if (OperatingSystem.IsWindows() || !IsCaseSensitiveFileSystem(Path.GetTempPath()))
            Assert.Ignore("Directories differing only by case are not distinct on this file system.");

        string root = Path.Combine(Path.GetTempPath(), "arch-linter-case-dirs-" + Guid.NewGuid().ToString("N"));
        string upper = Path.Combine(root, "src", "Domain");
        string lower = Path.Combine(root, "src", "domain");
        Directory.CreateDirectory(upper);
        Directory.CreateDirectory(lower);
        try
        {
            File.WriteAllText(Path.Combine(upper, "First.csproj"), ProjectFile("First"));
            File.WriteAllText(Path.Combine(upper, "Friend.cs"), FriendSource("Domain.Friend"));
            File.WriteAllText(Path.Combine(lower, "Second.csproj"), ProjectFile("Second"));
            File.WriteAllText(Path.Combine(lower, "Friend.cs"), FriendSource("domain.Friend"));

            BenchmarkWorkObserver observer = new();
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService().ResolveAndApply(
                CreateDocument("src/Domain/First.csproj", "src/domain/Second.csproj"),
                root, resolveAssemblyOutputs: false, observer, sourceTextCache: null, CancellationToken.None);

            Assert.That(observer.FriendAssemblySourceDirectoriesEnumerated, Is.EqualTo(2));
            Assert.That(discovery.DiscoveredProjects.Select(project =>
                    project.FriendAssemblies.Single().AssemblyName),
                Is.EquivalentTo(new[] { "Domain.Friend", "domain.Friend" }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SnapshotChangedDuringRead_IsNotCached()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        string path = $"{_repositoryRoot}/Type.cs";
        DateTime firstVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime secondVersion = firstVersion.AddMinutes(1);
        inner.AddFile(path, "first", firstVersion);
        MutatingReadFileSystem fileSystem = new(inner, path, "second", secondVersion);

        using ArchitectureSourceTextCache cache = new(fileSystem);
        BenchmarkWorkObserver observer = new();
        Assert.That(cache.GetOrRead(path, observer), Is.EqualTo("second"));
        Assert.That(observer.SourceTextCacheMisses, Is.EqualTo(2),
            "The unstable first read must be retried instead of being published as a snapshot.");
        Assert.That(cache.TryGet(path, out string? cached), Is.True);
        Assert.That(cached, Is.EqualTo("second"));
        Assert.That(cache.GetOrRead(path, observer), Is.EqualTo("second"));
        Assert.That(observer.SourceTextCacheHits, Is.EqualTo(1));
    }

    [Test]
    [CancelAfter(30_000)]
    public void ConcurrentMisses_RevalidateRacedEntryAndServeCurrentText()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        string path = $"{_repositoryRoot}/Type.cs";
        DateTime firstVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        inner.AddFile(path, "first", firstVersion);
        DelayedReadFileSystem fileSystem = new(inner, path);
        using ArchitectureSourceTextCache cache = new(fileSystem);

        Task<string> delayed = Task.Run(() => cache.GetOrRead(path));
        Assert.That(fileSystem.FirstReadEntered.Wait(TimeSpan.FromSeconds(10)), Is.True);

        // The second caller publishes a snapshot; a third change then makes that raced entry stale
        // before the delayed caller reaches the cache lock.
        inner.AddFile(path, "second", firstVersion.AddMinutes(1));
        string second = cache.GetOrRead(path);
        inner.AddFile(path, "third", firstVersion.AddMinutes(2));
        fileSystem.ReleaseFirst.Set();

        Assert.That(second, Is.EqualTo("second"));
        Assert.That(delayed.GetAwaiter().GetResult(), Is.EqualTo("third"));
        Assert.That(cache.TryGet(path, out string? final), Is.True);
        Assert.That(final, Is.EqualTo("third"));
    }

    [Test]
    public void ContinuouslyChangingFile_ThrowsInsteadOfServingUnconfirmedText()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        string path = $"{_repositoryRoot}/Type.cs";
        AddFile(inner, path, "v0");
        AlwaysChangingReadFileSystem fileSystem = new(inner, path);
        using ArchitectureSourceTextCache cache = new(fileSystem);

        Assert.Throws<IOException>(() => cache.GetOrRead(path));
        Assert.That(cache.TryGet(path, out _), Is.False);
    }

    [Test]
    public void CacheLease_HandsOffTheDiscoverySnapshotExactlyOnce()
    {
        using ArchitectureSourceTextCache discoveryCache = new();
        ArchitectureSourceTextCacheLease lease = new(discoveryCache);

        Assert.That(lease.TakeOrCreate(), Is.SameAs(discoveryCache));
        discoveryCache.Dispose();

        // A later materialization (validation -> dispose -> graph/baseline-diff) must not receive
        // the disposed instance, even when the same preparation object is reused.
        using ArchitectureSourceTextCache firstReplacement = lease.TakeOrCreate();
        using ArchitectureSourceTextCache secondReplacement = lease.TakeOrCreate();
        Assert.That(firstReplacement, Is.Not.SameAs(discoveryCache));
        Assert.That(secondReplacement, Is.Not.SameAs(firstReplacement));
    }

    [Test]
    public void SourceChangedBetweenProjects_SecondProjectUsesFreshFactsAndStaleness()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        DateTime sourceTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime outputTime = sourceTime.AddMinutes(10);
        DateTime changedTime = sourceTime.AddMinutes(20);
        string assemblyInfo = $"{_repositoryRoot}/AssemblyInfo.cs";
        string secondProject = $"{_repositoryRoot}/Second.csproj";

        inner.AddFile($"{_repositoryRoot}/First.csproj", ProjectFile("First"), sourceTime);
        inner.AddFile(secondProject, ProjectFile("Second"), sourceTime);
        inner.AddFile(assemblyInfo, FriendSource("First.Friend"), sourceTime);
        inner.AddFile(
            $"{_repositoryRoot}/bin/Debug/net10.0/First.dll", string.Empty, outputTime);
        inner.AddFile(
            $"{_repositoryRoot}/bin/Debug/net10.0/Second.dll", string.Empty, outputTime);

        MutateOnSecondProjectFileSystem fileSystem = new(
            inner, secondProject, assemblyInfo, FriendSource("Second.Friend"), changedTime);
        ArchitectureContractDocument document = CreateDocument("First.csproj", "Second.csproj");
        ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
            document, _repositoryRoot, resolveAssemblyOutputs: true,
            benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

        ArchitectureDiscoveredProject first =
            discovery.DiscoveredProjects.Single(project => project.AssemblyName == "First");
        ArchitectureDiscoveredProject second =
            discovery.DiscoveredProjects.Single(project => project.AssemblyName == "Second");
        Assert.That(first.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(new[] { "First.Friend" }));
        Assert.That(second.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(new[] { "Second.Friend" }));
        Assert.That(discovery.Diagnostics.Any(diagnostic =>
                diagnostic.Kind == "stale project build output" && diagnostic.Subject.Contains("Second.csproj")),
            Is.True, "The second project must see the source change in the staleness check.");
        Assert.That(discovery.Diagnostics.Any(diagnostic =>
                diagnostic.Kind == "stale project build output" && diagnostic.Subject.Contains("First.csproj")),
            Is.False);
    }

    private static IReadOnlyList<string> ReadFriends(
        FakeArchitectureFileSystem fileSystem, ArchitectureSourceTextCache cache)
    {
        string text = cache.GetOrRead($"{_repositoryRoot}/AssemblyInfo.cs");
        return ArchitectureProjectFileParser.ParseSourceFriendAssembliesFromText(
                $"{_repositoryRoot}/AssemblyInfo.cs", text)
            .Select(friend => friend.AssemblyName)
            .ToArray();
    }

    private static ProjectDiscoveryResult Discover(
        IArchitectureFileSystem fileSystem,
        BenchmarkWorkObserver observer,
        params string[] projects)
    {
        return Discover(fileSystem, observer, sourceTextCache: null, projects);
    }

    private static ProjectDiscoveryResult Discover(
        IArchitectureFileSystem fileSystem,
        BenchmarkWorkObserver observer,
        ArchitectureSourceTextCache? sourceTextCache,
        params string[] projects)
    {
        ArchitectureContractDocument document = CreateDocument(projects);
        return new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
            document, _repositoryRoot, resolveAssemblyOutputs: false, observer, sourceTextCache, CancellationToken.None);
    }

    private static ArchitectureContractDocument CreateDocument(params string[] projects)
    {
        return new ArchitectureContractDocument
        {
            Analysis = new ArchitectureAnalysisConfiguration { Projects = projects.ToList() },
        };
    }

    private static string NormalizeTestPath(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/');
    }

    private static bool IsCaseSensitiveFileSystem(string root)
    {
        string probe = Path.Combine(root, "arch-linter-case-probe");
        File.WriteAllText(probe, "x");
        try
        {
            return !File.Exists(probe.ToUpperInvariant());
        }
        finally
        {
            File.Delete(probe);
        }
    }

    private static void AddFile(FakeArchitectureFileSystem fileSystem, string path, string content)
    {
        fileSystem.AddFile(path, content, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    private static FakeArchitectureFileSystem CreateFileSystem()
    {
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(_repositoryRoot);
        return fileSystem;
    }

    private static string FriendSource(string friend) =>
        $"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"{friend}\")]";

    private static string ProjectFile(string assemblyName) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <AssemblyName>{assemblyName}</AssemblyName>
          </PropertyGroup>
        </Project>
        """;

    private class DelegatingFileSystem(IArchitectureFileSystem inner) : IArchitectureFileSystem
    {
        public virtual bool FileExists(string path) => inner.FileExists(path);

        public virtual string ReadAllText(string path) => inner.ReadAllText(path);

        public IEnumerable<string> ReadLines(string path) => inner.ReadLines(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption) =>
            inner.EnumerateFiles(path, searchPattern, searchOption);

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption) =>
            inner.EnumerateDirectories(path, searchPattern, searchOption);

        public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);

        public string GetCurrentDirectory() => inner.GetCurrentDirectory();
    }

    private sealed class UnreadableSourceFileSystem(IArchitectureFileSystem inner, string unreadablePath)
        : DelegatingFileSystem(inner)
    {
        public override string ReadAllText(string path)
        {
            if (string.Equals(NormalizeTestPath(path), NormalizeTestPath(unreadablePath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Simulated unreadable source file.");

            return base.ReadAllText(path);
        }
    }

    // Mutates the underlying file while the cache believes a read is in flight, so the bytes and
    // the observed version disagree at the end of that read.
    private sealed class MutatingReadFileSystem : DelegatingFileSystem
    {
        private readonly FakeArchitectureFileSystem _inner;
        private readonly string _target;
        private readonly string _replacement;
        private readonly DateTime _replacementVersion;
        private bool _changed;

        public MutatingReadFileSystem(
            FakeArchitectureFileSystem inner, string target, string replacement, DateTime replacementVersion)
            : base(inner)
        {
            _inner = inner;
            _target = target;
            _replacement = replacement;
            _replacementVersion = replacementVersion;
        }

        public override string ReadAllText(string path)
        {
            if (!_changed && string.Equals(NormalizeTestPath(path), NormalizeTestPath(_target), StringComparison.OrdinalIgnoreCase))
            {
                _changed = true;
                _inner.AddFile(path, _replacement, _replacementVersion);
            }

            return base.ReadAllText(path);
        }
    }

    // Forces two overlapping cache misses. The first caller captures text before waiting; the
    // second caller can therefore publish an entry that is stale by the time the first resumes.
    private sealed class DelayedReadFileSystem : DelegatingFileSystem
    {
        private readonly string _target;
        private int _readCount;

        public DelayedReadFileSystem(IArchitectureFileSystem inner, string target) : base(inner)
        {
            _target = target;
        }

        public ManualResetEventSlim FirstReadEntered { get; } = new(false);

        public ManualResetEventSlim ReleaseFirst { get; } = new(false);

        public override string ReadAllText(string path)
        {
            string text = base.ReadAllText(path);
            if (string.Equals(NormalizeTestPath(path), NormalizeTestPath(_target), StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _readCount) == 1)
            {
                FirstReadEntered.Set();
                ReleaseFirst.Wait(TimeSpan.FromSeconds(10));
            }

            return text;
        }
    }

    private sealed class AlwaysChangingReadFileSystem : DelegatingFileSystem
    {
        private readonly FakeArchitectureFileSystem _inner;
        private readonly string _target;
        private DateTime _version = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public AlwaysChangingReadFileSystem(FakeArchitectureFileSystem inner, string target) : base(inner)
        {
            _inner = inner;
            _target = target;
        }

        public override string ReadAllText(string path)
        {
            if (string.Equals(NormalizeTestPath(path), NormalizeTestPath(_target), StringComparison.OrdinalIgnoreCase))
            {
                _version = _version.AddMinutes(1);
                _inner.AddFile(path, $"v{_version.Minute}", _version);
            }

            return base.ReadAllText(path);
        }
    }

    private sealed class MutateOnSecondProjectFileSystem : DelegatingFileSystem
    {
        private readonly FakeArchitectureFileSystem _inner;
        private readonly string _targetProject;
        private readonly string _sourcePath;
        private readonly string _newContent;
        private readonly DateTime _newVersion;
        private bool _mutated;

        public MutateOnSecondProjectFileSystem(
            FakeArchitectureFileSystem inner,
            string targetProject,
            string sourcePath,
            string newContent,
            DateTime newVersion)
            : base(inner)
        {
            _inner = inner;
            _targetProject = targetProject;
            _sourcePath = sourcePath;
            _newContent = newContent;
            _newVersion = newVersion;
        }

        public override bool FileExists(string path)
        {
            if (!_mutated
                && string.Equals(
                    NormalizeTestPath(path), NormalizeTestPath(_targetProject), StringComparison.OrdinalIgnoreCase))
            {
                _mutated = true;
                _inner.AddFile(_sourcePath, _newContent, _newVersion);
            }

            return base.FileExists(path);
        }
    }
}
