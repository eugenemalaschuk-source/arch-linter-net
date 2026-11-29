using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Scanning;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Deterministic work/semantic assertions for issue #1132. Timing and allocation evidence lives in
// Benchmarking/SourceParsingReuseBenchmarkHarness.cs; these tests never depend on wall-clock time.
[TestFixture]
public sealed partial class SourceParsingReuseTests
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
            Is.EquivalentTo(["First.Friend", "Second.Friend"]));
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
            Is.EquivalentTo(["Root.Friend", "Child.Friend"]));
        Assert.That(child.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(["Child.Friend"]));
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

        IReadOnlyList<ArchitectureDeclaredTypeParser.ParsedTypeInfo> withSymbol = ArchitectureDeclaredTypeParser.ParseSourceText(ConditionalSource, ["CUSTOM_SYMBOL"], observer);
        IReadOnlyList<ArchitectureDeclaredTypeParser.ParsedTypeInfo> withoutSymbol = ArchitectureDeclaredTypeParser.ParseSourceText(ConditionalSource, null, observer);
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
        Assert.That(ReadFriends(firstRunCache), Is.EqualTo(["First.Friend"]));

        AddFile(fileSystem, assemblyInfoPath, FriendSource("Second.Friend"));

        using ArchitectureSourceTextCache secondRunCache = new(fileSystem);
        BenchmarkWorkObserver secondObserver = new();
        Discover(fileSystem, secondObserver, secondRunCache, "Sample.csproj");
        Assert.That(ReadFriends(secondRunCache), Is.EqualTo(["Second.Friend"]));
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
                Assert.That(cache.TryGet(third, out string retained), Is.True);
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
                // The namespace gate keeps its original ReadLines call per candidate; the text
                // snapshot itself is a cache hit, so no second physical read is added.
                Assert.That(observer.MethodBodySourceFileReads, Is.EqualTo(2));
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
                    root, layer, ["src"], ArchitectureFileSystem.Real, CancellationToken.None, benchmarkWorkObserver: null)
                .Select(file => Path.GetFileName(file.Path)).ToArray();
            using ArchitectureSourceTextCache cache = new();
            IReadOnlyList<string> cached = ArchitectureSourceScanner.FindMatchingSourceFileInputs(
                    root, layer, ["src"], ArchitectureFileSystem.Real, CancellationToken.None, null, cache)
                .Select(file => Path.GetFileName(file.Path)).ToArray();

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
                Is.EquivalentTo(["Domain.Friend", "domain.Friend"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Test]
    public void SameTimestampSizeChangeBetweenProjects_IsSeenBySecondProject()
    {
        string root = Path.Combine(_repositoryRoot, "size-change-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string assemblyInfo = Path.Combine(root, "AssemblyInfo.cs");
            File.WriteAllText(Path.Combine(root, "First.csproj"), ProjectFile("First"));
            File.WriteAllText(Path.Combine(root, "Second.csproj"), ProjectFile("Second"));
            File.WriteAllText(assemblyInfo, FriendSource("Old.Friend"));
            File.SetLastWriteTimeUtc(assemblyInfo, stableVersion);

            MutateKeepingTimestampFileSystem fileSystem = new(
                ArchitectureFileSystem.Real,
                Path.Combine(root, "Second.csproj"),
                assemblyInfo,
                FriendSource("Much.Longer.New.Friend"),
                stableVersion);
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("First.csproj", "Second.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

            Assert.That(
                discovery.DiscoveredProjects.Single(project => project.AssemblyName == "First")
                    .FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["Old.Friend"]));
            Assert.That(
                discovery.DiscoveredProjects.Single(project => project.AssemblyName == "Second")
                    .FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["Much.Longer.New.Friend"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SameTimestampSizeChangeDuringInventory_IsRetried()
    {
        string root = Path.Combine(_repositoryRoot, "size-change-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string assemblyInfo = Path.Combine(root, "AssemblyInfo.cs");
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile("Sample"));
            File.WriteAllText(Path.Combine(root, "Other.csproj"), ProjectFile("Other"));
            File.WriteAllText(assemblyInfo, FriendSource("Old.Friend"));
            File.SetLastWriteTimeUtc(assemblyInfo, stableVersion);

            MutateOnReadKeepingTimestampFileSystem fileSystem = new(
                ArchitectureFileSystem.Real,
                assemblyInfo,
                FriendSource("New.Longer.Friend"),
                stableVersion);
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("Sample.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

            Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["New.Longer.Friend"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void AbaVersionDuringInventory_IsRejectedByContentVerification()
    {
        string root = Path.Combine(_repositoryRoot, "aba-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string assemblyInfo = Path.Combine(root, "AssemblyInfo.cs");
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile("Sample"));
            File.WriteAllText(Path.Combine(root, "Other.csproj"), ProjectFile("Other"));
            File.WriteAllText(assemblyInfo, FriendSource("Old.Friend"));
            File.SetLastWriteTimeUtc(assemblyInfo, stableVersion);

            AbaFileSystem fileSystem = new(
                ArchitectureFileSystem.Real, assemblyInfo, FriendSource("New.Friend"), stableVersion);
            using ArchitectureSourceTextCache cache = new(fileSystem);
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("Sample.csproj", "Other.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, cache, CancellationToken.None);

            Assert.That(discovery.DiscoveredProjects.SelectMany(project => project.FriendAssemblies)
                    .Select(friend => friend.AssemblyName),
                Is.EqualTo(["Old.Friend", "Old.Friend"]),
                "A snapshot built from version B must not be published under a restored version A.");
            Assert.That(cache.TryGet(assemblyInfo, out string cachedText), Is.True);
            Assert.That(cachedText, Does.Contain("Old.Friend"),
            "The rejected version-B text must have been evicted from the shared cache.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void DiscoveryWithAndWithoutCache_ProducesEquivalentFacts()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        DateTime baseTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        fileSystem.AddFile($"{_repositoryRoot}/AssemblyInfo.cs", FriendSource("Shared.Friend"), baseTime);
        fileSystem.AddFile($"{_repositoryRoot}/First.csproj", ProjectFile("First"), baseTime);
        fileSystem.AddFile($"{_repositoryRoot}/Second.csproj", ProjectFile("Second"), baseTime);
        fileSystem.AddFile($"{_repositoryRoot}/bin/Debug/net10.0/First.dll", string.Empty, baseTime.AddMinutes(10));
        fileSystem.AddFile($"{_repositoryRoot}/bin/Debug/net10.0/Second.dll", string.Empty, baseTime.AddMinutes(-10));

        using ArchitectureSourceTextCache cache = new(fileSystem);
        ArchitectureProjectDiscoveryService service = new(fileSystem);
        ProjectDiscoveryResult cached = service.ResolveAndApply(
            CreateDocument("First.csproj", "Second.csproj"), _repositoryRoot, true,
            benchmarkWorkObserver: null, cache, CancellationToken.None);
        ProjectDiscoveryResult direct = service.ResolveAndApply(
            CreateDocument("First.csproj", "Second.csproj"), _repositoryRoot, true,
            benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(cached.TargetAssemblyNames, Is.EqualTo(direct.TargetAssemblyNames));
            Assert.That(cached.ResolvedAssemblyPaths, Is.EqualTo(direct.ResolvedAssemblyPaths));
            Assert.That(cached.DiscoveredProjects.SelectMany(project => project.FriendAssemblies)
                    .Select(friend => (friend.AssemblyName, friend.SourcePath)),
                Is.EqualTo(direct.DiscoveredProjects.SelectMany(project => project.FriendAssemblies)
                    .Select(friend => (friend.AssemblyName, friend.SourcePath))));
            Assert.That(cached.Diagnostics.Select(diagnostic => (diagnostic.Kind, diagnostic.Subject)),
                Is.EqualTo(direct.Diagnostics.Select(diagnostic => (diagnostic.Kind, diagnostic.Subject))));
            Assert.That(cached.Diagnostics.Select(diagnostic => diagnostic.Kind),
                Has.Some.EqualTo("stale project build output"));
        });
    }

    private static IReadOnlyList<string> ReadFriends(ArchitectureSourceTextCache cache)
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

    private static string FriendSource(string friend)
    {
        return $"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"{friend}\")]";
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


    private sealed class MutateKeepingTimestampFileSystem(
        IArchitectureFileSystem inner, string targetProject, string sourcePath, string newContent, DateTime preservedTime)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private bool _mutated;

        public override bool FileExists(string path)
        {
            if (!_mutated
                && string.Equals(
                    NormalizeTestPath(path), NormalizeTestPath(targetProject), StringComparison.OrdinalIgnoreCase))
            {
                _mutated = true;
                File.WriteAllText(sourcePath, newContent);
                File.SetLastWriteTimeUtc(sourcePath, preservedTime);
            }

            return base.FileExists(path);
        }
    }

    private sealed class MutateOnReadKeepingTimestampFileSystem(
        IArchitectureFileSystem inner, string sourcePath, string newContent, DateTime preservedTime)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private bool _changed;

        public override string ReadAllText(string path)
        {
            if (!_changed
                && string.Equals(
                    NormalizeTestPath(path), NormalizeTestPath(sourcePath), StringComparison.OrdinalIgnoreCase))
            {
                _changed = true;
                File.WriteAllText(sourcePath, newContent);
                File.SetLastWriteTimeUtc(sourcePath, preservedTime);
            }

            return base.ReadAllText(path);
        }
    }

    [Test]
    public void SingleProjectAbaWithCache_IsRejected()
    {
        string root = Path.Combine(_repositoryRoot, "aba-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string assemblyInfo = Path.Combine(root, "AssemblyInfo.cs");
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile("Sample"));
            File.WriteAllText(assemblyInfo, FriendSource("Old.Friend"));
            File.SetLastWriteTimeUtc(assemblyInfo, stableVersion);

            AbaFileSystem fileSystem = new(
                ArchitectureFileSystem.Real, assemblyInfo, FriendSource("New.Friend"), stableVersion);
            using ArchitectureSourceTextCache cache = new(fileSystem);
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("Sample.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, cache, CancellationToken.None);

            Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["Old.Friend"]));
            Assert.That(cache.TryGet(assemblyInfo, out string cachedText), Is.True);
            Assert.That(cachedText, Does.Contain("Old.Friend"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SourceChangedDuringVerification_IsRetriedBeforePublication()
    {
        string root = Path.Combine(_repositoryRoot, "verify-change-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string assemblyInfo = Path.Combine(root, "AssemblyInfo.cs");
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile("Sample"));
            File.WriteAllText(assemblyInfo, FriendSource("Old.Friend"));
            File.SetLastWriteTimeUtc(assemblyInfo, stableVersion);

            MutateOnSecondReadFileSystem fileSystem = new(
                ArchitectureFileSystem.Real, assemblyInfo, FriendSource("New.Friend"), stableVersion);
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("Sample.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

            Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["New.Friend"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void ChangeAfterAVerifiedFile_IsCaughtByFinalFingerprintCheck()
    {
        string root = Path.Combine(_repositoryRoot, "late-change-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            DateTime initialVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string firstSource = Path.Combine(root, "A.cs");
            string secondSource = Path.Combine(root, "B.cs");
            File.WriteAllText(Path.Combine(root, "Sample.csproj"), ProjectFile("Sample"));
            File.WriteAllText(firstSource, FriendSource("A.Friend"));
            File.WriteAllText(secondSource, "namespace Sample; class B { }");
            File.SetLastWriteTimeUtc(firstSource, initialVersion);

            MutateAfterFirstVerificationFileSystem fileSystem = new(
                ArchitectureFileSystem.Real, firstSource, secondSource,
                FriendSource("A.Changed.Friend"), initialVersion.AddMinutes(1));
            ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
                CreateDocument("Sample.csproj"), root, resolveAssemblyOutputs: false,
                benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

            Assert.That(discovery.DiscoveredProjects.Single().FriendAssemblies.Select(friend => friend.AssemblyName),
                Is.EqualTo(["A.Changed.Friend"]),
                "A change after A.cs passed checksum verification must be caught before publication.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class AbaFileSystem(IArchitectureFileSystem inner, string sourcePath, string versionB, DateTime preservedVersion)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private int _stage;

        public override string ReadAllText(string path)
        {
            if (_stage == 0 && string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                _stage = 1;
                File.WriteAllText(sourcePath, versionB);
                File.SetLastWriteTimeUtc(sourcePath, preservedVersion);
            }

            return base.ReadAllText(path);
        }

        public override ArchitectureSourceFileVersion GetVersion(string path)
        {
            if (_stage == 1 && string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                _stage = 2;
                File.WriteAllText(sourcePath, FriendSource("Old.Friend"));
                File.SetLastWriteTimeUtc(sourcePath, preservedVersion);
            }

            return base.GetVersion(path);
        }
    }

    private sealed class MutateOnSecondReadFileSystem(
        IArchitectureFileSystem inner, string sourcePath, string newContent, DateTime preservedVersion)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private int _reads;

        public override string ReadAllText(string path)
        {
            if (string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _reads) == 2)
            {
                File.WriteAllText(sourcePath, newContent);
                File.SetLastWriteTimeUtc(sourcePath, preservedVersion);
            }

            return base.ReadAllText(path);
        }
    }

    private sealed class MutateAfterFirstVerificationFileSystem(
        IArchitectureFileSystem inner,
        string firstSource,
        string secondSource,
        string replacement,
        DateTime laterVersion)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private int _secondSourceReads;

        public override string ReadAllText(string path)
        {
            if (string.Equals(path, secondSource, StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _secondSourceReads) == 2)
            {
                File.WriteAllText(firstSource, replacement);
                File.SetLastWriteTimeUtc(firstSource, laterVersion);
            }

            return base.ReadAllText(path);
        }
    }
}
