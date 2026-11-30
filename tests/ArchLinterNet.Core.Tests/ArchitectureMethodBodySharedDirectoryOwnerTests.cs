using System.Diagnostics;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Resolution;
using ArchLinterNet.Core.Scanning;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
[Category("E2E")]
public sealed class ArchitectureMethodBodySharedDirectoryOwnerTests
{
    private const string RuntimeProjectPath = "Assets/Unity/FirstIce.Game.csproj";
    private const string EditorProjectPath = "Assets/Unity/FirstIce.Game.Editor.csproj";
    private static readonly string[] _targetFrameworks = ["net10.0"];

    private string _fixtureRoot = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _fixtureRoot = Path.Combine(Path.GetTempPath(), $"arch-linter-shared-owner-{Guid.NewGuid():N}");
        string unityDirectory = Path.Combine(_fixtureRoot, "Assets", "Unity");
        Directory.CreateDirectory(unityDirectory);
        Directory.CreateDirectory(Path.Combine(_fixtureRoot, "Assets", "Shared"));

        File.WriteAllText(Path.Combine(unityDirectory, "Directory.Build.props"), """
            <Project>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Game'">
                <BaseIntermediateOutputPath>obj-runtime/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-runtime/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-runtime/</BaseOutputPath>
              </PropertyGroup>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Game.Editor'">
                <BaseIntermediateOutputPath>obj-editor/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-editor/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-editor/</BaseOutputPath>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(unityDirectory, "FirstIce.Game.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>FirstIce.Game</AssemblyName>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Runtime.cs" />
                <Compile Include="../Shared/SharedFont.cs" Link="SharedFont.cs" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(unityDirectory, "FirstIce.Game.Editor.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>FirstIce.Game.Editor</AssemblyName>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="EditorFontBuilder.cs" />
                <Compile Include="../Shared/SharedFont.cs" Link="SharedFont.cs" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(unityDirectory, "Runtime.cs"), """
            namespace FirstIce.Runtime;

            public static class RuntimeFont
            {
                public static void Build() { }
            }
            """);

        File.WriteAllText(Path.Combine(unityDirectory, "EditorFontBuilder.cs"), """
            namespace FirstIce.Game.Editor;

            public static class FontBuilder
            {
                public static void Build() => System.Console.WriteLine("editor-only font");
            }
            """);

        File.WriteAllText(Path.Combine(unityDirectory, "Orphan.cs"), """
            namespace FirstIce.Orphans;

            public static class Orphan
            {
                public static void Build() => System.Console.WriteLine("owned by no project");
            }
            """);

        File.WriteAllText(Path.Combine(_fixtureRoot, "Assets", "Shared", "SharedFont.cs"), """
            namespace FirstIce.Game.Linked;

            public static class SharedFont
            {
                public static void Build() => System.Console.WriteLine("linked into both projects");
            }
            """);

        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, RuntimeProjectPath));
        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, EditorProjectPath));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_fixtureRoot))
        {
            Directory.Delete(_fixtureRoot, recursive: true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Prepare_SameDirectoryWithDisjointCompileItems_OwnsEditorSourceInEitherProjectOrder(bool reverseOrder)
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game", ["Assets/Unity"], reverseOrder, out _);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("FirstIce.Game.Editor"));
            Assert.That(preparation.FallbackReason, Is.Null);
        });
    }

    [Test]
    public void MethodBodyEvidence_UsesEvaluatedCompileOwnerForOverlappingNamespace()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game", ["Assets/Unity"], false, out _);
        var baselineCandidates = new List<ArchitectureBaselineCandidate>();
        var executionContext = new ArchitectureContractExecutionContext(
            "no-editor-api", "no-editor-api", Array.Empty<ArchitectureIgnoredViolation>(),
            enableUnmatchedIgnoreTracking: true, contractGroup: "strict_method_body",
            baselineCandidates: baselineCandidates);

        List<ArchitectureViolation> violations = ArchitectureSourceScanner.FindMethodBodyViolationsWithObserver(
            new ArchitectureMethodBodyScanRequest
            {
                RepositoryRoot = _fixtureRoot,
                SourceNamespacePrefix = "FirstIce.Game",
                ForbiddenCallPatterns = ["Console.WriteLine"],
                ExecutionContext = executionContext,
                SourceRoots = ["Assets/Unity"],
                SourceLayer = new ArchitectureLayer { Namespace = "FirstIce.Game" },
                PreparedSourceFilePaths = preparation.SourceFilePaths,
                PreparedCompilation = preparation.Compilation,
                SourceAssemblyHint = preparation.SourceAssemblyHint,
            }).ToList();

        Assert.That(violations, Has.Count.EqualTo(1));
        string[] evidenceAssemblies = baselineCandidates
            .Where(candidate => candidate.SourceType == violations[0].SourceType && candidate.Identity is not null)
            .Select(candidate => candidate.Identity!.SourceAssembly!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(violations[0].ForbiddenReferences.Any(reference => reference.Contains("Console.WriteLine")), Is.True);
            Assert.That(evidenceAssemblies, Is.EqualTo(new[] { "FirstIce.Game.Editor" }),
                "Method-body evidence must carry the evaluated compile owner, not the first same-directory project.");
        });
    }

    [Test]
    public void Prepare_LinkedFileInBothProjects_ReportsAmbiguityWithoutInventingAnOwner()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game.Linked", ["Assets"], false, out _);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("multiple evaluated project compile inventories"));
        });
    }

    [Test]
    public void Prepare_FileAbsentFromAllCompileInventories_ReportsMissingOwnershipWithoutInventingAnOwner()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Orphans", ["Assets/Unity"], false, out _);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("contain none of this contract's source files"));
        });
    }

    private ArchitectureMethodBodyPreparation Prepare(
        string layerNamespace,
        string[] sourceRoots,
        bool reverseOrder,
        out BenchmarkWorkObserver observer)
    {
        ArchitectureDiscoveredProject runtime = new(RuntimeProjectPath, "FirstIce.Game", _targetFrameworks);
        ArchitectureDiscoveredProject editor = new(EditorProjectPath, "FirstIce.Game.Editor", _targetFrameworks);
        ArchitectureDiscoveredProject[] projects = reverseOrder ? [editor, runtime] : [runtime, editor];
        var projectDiscovery = new ProjectDiscoveryResult(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<ArchitectureProjectDiscoveryDiagnostic>())
        {
            DiscoveredProjects = projects,
        };

        observer = new BenchmarkWorkObserver();
        using ArchitectureMethodBodyPreparationCache cache = new();
        return cache.Prepare(
            _fixtureRoot,
            new ArchitectureLayer { Namespace = layerNamespace },
            sourceRoots,
            preprocessorSymbols: null,
            projectDiscovery,
            buildConfiguration: "Debug",
            cancellationToken: CancellationToken.None,
            benchmarkWorkObserver: observer);
    }

    private static void RunDotnet(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"'dotnet' failed with exit code {process.ExitCode}.\n{stdout}\n{stderr}");
        }
    }
}
