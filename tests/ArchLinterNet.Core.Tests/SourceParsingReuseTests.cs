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
    private const string RepositoryRoot = "/repo";

    [Test]
    public void SharedProjectDirectory_ParsesSourceOnceAndReportsCompleteFriendsForEveryProject()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        AddFile(fileSystem, $"{RepositoryRoot}/AssemblyInfo.cs", FriendSource("Shared.Friend"));
        for (int index = 1; index <= 3; index++)
        {
            AddFile(fileSystem, $"{RepositoryRoot}/Type{index}.cs", $"namespace Shared; public class Type{index} {{ }}");
        }

        foreach (string name in new[] { "First", "Second", "Third" })
        {
            AddFile(fileSystem, $"{RepositoryRoot}/{name}.csproj", ProjectFile(name));
        }

        // Only the first project carries a project-level friend declaration.
        AddFile(fileSystem,
            $"{RepositoryRoot}/First.csproj",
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
            fileSystem.AddDirectory($"{RepositoryRoot}/{directory}");
            AddFile(fileSystem, $"{RepositoryRoot}/{directory}/{directory}.csproj", ProjectFile(directory));
            AddFile(fileSystem, $"{RepositoryRoot}/{directory}/AssemblyInfo.cs", FriendSource($"{directory}.Friend"));
            AddFile(fileSystem, $"{RepositoryRoot}/{directory}/Type.cs", $"namespace {directory}; public class Type {{ }}");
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
        fileSystem.AddDirectory($"{RepositoryRoot}/src");
        AddFile(fileSystem, $"{RepositoryRoot}/Root.csproj", ProjectFile("Root"));
        AddFile(fileSystem, $"{RepositoryRoot}/src/Child.csproj", ProjectFile("Child"));
        AddFile(fileSystem, $"{RepositoryRoot}/AssemblyInfo.cs", FriendSource("Root.Friend"));
        AddFile(fileSystem, $"{RepositoryRoot}/src/ChildInfo.cs", FriendSource("Child.Friend"));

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
        AddFile(fileSystem, $"{RepositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        AddFile(fileSystem, $"{RepositoryRoot}/Conditional.cs", ConditionalSource);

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
        AddFile(inner, $"{RepositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        AddFile(inner, $"{RepositoryRoot}/AssemblyInfo.cs", FriendSource("Broken.Friend"));
        UnreadableSourceFileSystem fileSystem = new(inner, $"{RepositoryRoot}/AssemblyInfo.cs");

        BenchmarkWorkObserver observer = new();
        ProjectDiscoveryResult discovery = Discover(fileSystem, observer, "Sample.csproj");

        Assert.That(discovery.DiscoveredProjects, Is.Empty);
        Assert.That(discovery.Diagnostics.Select(diagnostic => diagnostic.Kind),
            Has.Some.EqualTo("unparsable project file"));
        Assert.That(observer.ProjectFileParses, Is.EqualTo(1));
    }

    [Test]
    public void NewRunWithNewCache_ObservesChangedSourceInsteadOfStaleText()
    {
        FakeArchitectureFileSystem fileSystem = CreateFileSystem();
        AddFile(fileSystem, $"{RepositoryRoot}/Sample.csproj", ProjectFile("Sample"));
        string assemblyInfoPath = $"{RepositoryRoot}/AssemblyInfo.cs";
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

    private static IReadOnlyList<string> ReadFriends(
        FakeArchitectureFileSystem fileSystem, ArchitectureSourceTextCache cache)
    {
        string text = cache.GetOrRead($"{RepositoryRoot}/AssemblyInfo.cs");
        return ArchitectureProjectFileParser.ParseSourceFriendAssembliesFromText(
                $"{RepositoryRoot}/AssemblyInfo.cs", text)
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
            document, RepositoryRoot, resolveAssemblyOutputs: false, observer, sourceTextCache, CancellationToken.None);
    }

    private static ArchitectureContractDocument CreateDocument(params string[] projects)
    {
        return new ArchitectureContractDocument
        {
            Analysis = new ArchitectureAnalysisConfiguration { Projects = projects.ToList() },
        };
    }

    private static void AddFile(FakeArchitectureFileSystem fileSystem, string path, string content)
    {
        fileSystem.AddFile(path, content, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    private static FakeArchitectureFileSystem CreateFileSystem()
    {
        FakeArchitectureFileSystem fileSystem = new();
        fileSystem.AddDirectory(RepositoryRoot);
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

    private sealed class UnreadableSourceFileSystem(
        IArchitectureFileSystem inner, string unreadablePath) : IArchitectureFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public string ReadAllText(string path)
        {
            if (string.Equals(path, unreadablePath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Simulated unreadable source file.");

            return inner.ReadAllText(path);
        }

        public IEnumerable<string> ReadLines(string path) => inner.ReadLines(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption) =>
            inner.EnumerateFiles(path, searchPattern, searchOption);

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption) =>
            inner.EnumerateDirectories(path, searchPattern, searchOption);

        public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);

        public string GetCurrentDirectory() => inner.GetCurrentDirectory();
    }
}
