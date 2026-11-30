using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Discovery.Abstractions;
using ArchLinterNet.Core.Execution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Fast algorithm-level regressions: deterministic fake compile inventories, no MSBuild subprocesses.
[TestFixture]
public sealed class ArchitectureMethodBodyOwnershipResolutionTests
{
    private static readonly string[] _targetFrameworks = ["net10.0"];

    private string _root = null!;
    private string _owned = null!;
    private string _orphan = null!;
    private string _linkedFromRuntime = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"arch-linter-ownership-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_root, "src", "Runtime"));
        Directory.CreateDirectory(Path.Combine(_root, "src", "Editor"));
        Directory.CreateDirectory(Path.Combine(_root, "src", "Shared"));

        _owned = Path.Combine(_root, "src", "Runtime", "Owned.cs");
        _orphan = Path.Combine(_root, "src", "Shared", "Orphan.cs");
        _linkedFromRuntime = Path.Combine(_root, "src", "Runtime", "LinkedFromRuntime.cs");
        File.WriteAllText(_owned, "namespace Fixture.Owned;\npublic class Owned { }\n");
        File.WriteAllText(_orphan, "namespace Fixture.Orphan;\npublic class Orphan { }\n");
        File.WriteAllText(_linkedFromRuntime, "namespace FixtureLinkedFromRuntime;\npublic class LinkedFromRuntime { }\n");
        File.WriteAllText(Path.Combine(_root, "src", "Editor", "EditorOwned.cs"),
            "namespace Fixture.EditorOnly;\npublic class EditorOwned { }\n");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void AllInventoriesUnavailable_MixedOwnedAndOrphanSources_NoOwnerIsClaimed()
    {
        var resolver = new FakeResolver(_root);
        ArchitectureDiscoveredProject[] projects = [Project("src/Runtime/Runtime.csproj", "Runtime")];

        ArchitectureMethodBodyPreparation preparation = Prepare("Fixture", ["src/Runtime", "src/Shared"], projects, resolver);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("zero, ambiguous, or multiple"));
        });
    }

    [Test]
    public void AllInventoriesUnavailable_SingleDirectoryOwner_PreservesIdentity()
    {
        var resolver = new FakeResolver(_root);
        ArchitectureDiscoveredProject[] projects = [Project("src/Runtime/Runtime.csproj", "Runtime")];

        ArchitectureMethodBodyPreparation preparation = Prepare("Fixture", ["src/Runtime"], projects, resolver);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("Runtime"));
            Assert.That(preparation.FallbackReason, Does.Contain("could not be evaluated"));
        });
    }

    [Test]
    public void CompileInventories_SharedFileInSeparateProjectDirectories_NoOwnerIsClaimed()
    {
        var resolver = new FakeResolver(_root);
        resolver.Include("src/Runtime/Runtime.csproj", _owned);
        resolver.Include("src/Editor/Editor.csproj", _owned);
        ArchitectureDiscoveredProject[] projects =
        [
            Project("src/Runtime/Runtime.csproj", "Runtime"),
            Project("src/Editor/Editor.csproj", "Editor"),
        ];

        ArchitectureMethodBodyPreparation preparation = Prepare("Fixture", ["src/Runtime"], projects, resolver);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("shared by multiple evaluated project compile inventories"));
        });
    }

    [Test]
    public void CompileInventories_FilePhysicallyInRuntimeButLinkedOnlyByEditor_UsesEditorOwner()
    {
        var resolver = new FakeResolver(_root);
        resolver.Include("src/Runtime/Runtime.csproj");
        resolver.Include("src/Editor/Editor.csproj", _linkedFromRuntime);
        ArchitectureDiscoveredProject[] projects =
        [
            Project("src/Runtime/Runtime.csproj", "Runtime"),
            Project("src/Editor/Editor.csproj", "Editor"),
        ];

        ArchitectureMethodBodyPreparation preparation =
            Prepare("FixtureLinkedFromRuntime", ["src/Runtime"], projects, resolver);

        Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("Editor"));
        Assert.That(preparation.FallbackReason, Is.Null);
    }

    [Test]
    public void PartiallyAvailableInventories_UnknownCandidateBlocksUniqueness()
    {
        var resolver = new FakeResolver(_root);
        resolver.Include("src/Runtime/Runtime.csproj", _owned);
        ArchitectureDiscoveredProject[] projects =
        [
            Project("src/Runtime/Runtime.csproj", "Runtime"),
            Project("src/Editor/Editor.csproj", "Editor"),
        ];

        ArchitectureMethodBodyPreparation preparation = Prepare("Fixture", ["src/Runtime"], projects, resolver);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("cannot be verified"));
        });
    }

    [Test]
    public void CompileInventory_UsesPolicyConfigurationAndTargetFramework()
    {
        var resolver = new FakeResolver(_root);
        resolver.Include("src/Runtime/Runtime.csproj", _owned);

        _ = Prepare(
            "Fixture", ["src/Runtime"], [Project("src/Runtime/Runtime.csproj", "Runtime")],
            resolver, configuration: "Release", targetFramework: "net10.0");

        Assert.Multiple(() =>
        {
            Assert.That(resolver.LastConfiguration, Is.EqualTo("Release"));
            Assert.That(resolver.LastTargetFramework, Is.EqualTo("net10.0"));
        });
    }

    [Test]
    public void MultiTargetedProjectWithoutPolicyFramework_ReportsUnknownWithoutEvaluating()
    {
        var resolver = new FakeResolver(_root);
        ArchitectureDiscoveredProject multiTargeted =
            Project("src/Runtime/Runtime.csproj", "Runtime", ["net9.0", "net10.0"]);

        ArchitectureMethodBodyPreparation preparation =
            Prepare("Fixture", ["src/Runtime"], [multiTargeted], resolver);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("neither analysis.target_framework nor a unique discovered build output"));
            Assert.That(resolver.CallCount, Is.Zero);
        });
    }

    [Test]
    public void MultiTargetedProjectWithUniqueDiscoveredOutput_UsesThatFramework()
    {
        var resolver = new FakeResolver(_root);
        resolver.Include("src/Runtime/Runtime.csproj", _owned);
        ArchitectureDiscoveredProject multiTargeted =
            Project("src/Runtime/Runtime.csproj", "Runtime", ["net9.0", "net10.0"]);
        var discovery = new ProjectDiscoveryResult(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<ArchitectureProjectDiscoveryDiagnostic>())
        {
            DiscoveredProjects = [multiTargeted],
            ResolvedAssemblyPathsByNormalizedProjectPath = new Dictionary<string, string>
            {
                ["src/Runtime/Runtime.csproj"] = Path.Combine(
                    _root, "src", "Runtime", "bin", "Debug", "net9.0", "Runtime.dll"),
            },
        };

        using ArchitectureMethodBodyPreparationCache cache = new(projectRoslynContextResolver: resolver);
        ArchitectureMethodBodyPreparation preparation = cache.Prepare(
            _root, new ArchitectureLayer { Namespace = "Fixture" }, ["src/Runtime"],
            preprocessorSymbols: null, discovery, "Debug", CancellationToken.None, benchmarkWorkObserver: null);

        Assert.Multiple(() =>
        {
            Assert.That(resolver.LastTargetFramework, Is.EqualTo("net9.0"));
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("Runtime"));
            Assert.That(preparation.FallbackReason, Is.Null);
        });
    }

    [Test]
    public void ColdSession_ResolvesEveryDiscoveredProjectOnceAndReusesItWithinTheSession()
    {
        var resolver = new FakeResolver(_root);
        var projects = new List<ArchitectureDiscoveredProject>();
        for (int index = 0; index < 10; index++)
        {
            projects.Add(Project($"Project{index}/Project{index}.csproj", $"Assembly{index}"));
        }

        using ArchitectureMethodBodyPreparationCache cache = new(projectRoslynContextResolver: resolver);
        var discovery = new ProjectDiscoveryResult(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<ArchitectureProjectDiscoveryDiagnostic>())
        {
            DiscoveredProjects = projects,
        };

        for (int index = 0; index < 2; index++)
        {
            ArchitectureMethodBodyPreparation prepared = cache.Prepare(
                _root, new ArchitectureLayer { Namespace = "Fixture.EditorOnly" }, ["src/Editor"],
                preprocessorSymbols: null, discovery, "Debug", CancellationToken.None, benchmarkWorkObserver: null);
            Assert.That(prepared.SourceFilePaths, Is.Not.Empty);
        }

        Assert.That(resolver.CallCount, Is.EqualTo(10),
            "A cold session evaluates each discovered project once; repeated contracts reuse the cached evaluation.");
    }

    private ArchitectureMethodBodyPreparation Prepare(
        string layerNamespace,
        string[] sourceRoots,
        ArchitectureDiscoveredProject[] projects,
        FakeResolver resolver,
        string configuration = "Debug",
        string? targetFramework = null)
    {
        using ArchitectureMethodBodyPreparationCache cache = new(projectRoslynContextResolver: resolver);
        var discovery = new ProjectDiscoveryResult(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<ArchitectureProjectDiscoveryDiagnostic>())
        {
            DiscoveredProjects = projects,
        };

        return cache.Prepare(
            _root, new ArchitectureLayer { Namespace = layerNamespace }, sourceRoots,
            preprocessorSymbols: null, discovery, configuration, CancellationToken.None,
            benchmarkWorkObserver: null, targetFramework);
    }

    private static ArchitectureDiscoveredProject Project(
        string relativePath, string assemblyName, IReadOnlyList<string>? frameworks = null)
    {
        return new ArchitectureDiscoveredProject(
            relativePath, assemblyName, frameworks ?? _targetFrameworks);
    }

    private sealed class FakeResolver(string root) : IArchitectureProjectRoslynContextResolver
    {
        private readonly Dictionary<string, List<string>> _compileFiles = new(StringComparer.OrdinalIgnoreCase);

        public int CallCount { get; private set; }

        public string? LastConfiguration { get; private set; }

        public string? LastTargetFramework { get; private set; }

        public void Include(string projectRelativePath, params string[] sourceFiles)
        {
            string key = Path.GetFullPath(Path.Combine(root, projectRelativePath)).Replace('\\', '/');
            if (!_compileFiles.TryGetValue(key, out List<string>? files))
            {
                files = new List<string>();
                _compileFiles.Add(key, files);
            }

            files.AddRange(sourceFiles);
        }

        public ArchitectureProjectRoslynResolution Resolve(
            string projectAbsolutePath,
            string configuration,
            string? targetFramework,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            LastConfiguration = configuration;
            LastTargetFramework = targetFramework;
            string key = Path.GetFullPath(projectAbsolutePath).Replace('\\', '/');
            if (!_compileFiles.TryGetValue(key, out List<string>? files))
            {
                return ArchitectureProjectRoslynResolution.Failure("fixture evaluation failure");
            }

            return ArchitectureProjectRoslynResolution.Success(
                new ArchitectureProjectRoslynContext(projectAbsolutePath, files, Array.Empty<string>()));
        }
    }
}
