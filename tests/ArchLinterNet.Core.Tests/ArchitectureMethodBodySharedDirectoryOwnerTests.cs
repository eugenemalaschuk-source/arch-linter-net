using System.Diagnostics;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.Execution;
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
    private const string SplitRuntimeProjectPath = "Assets/Split/Runtime/FirstIce.Split.Runtime.csproj";
    private const string SplitEditorProjectPath = "Assets/Split/Editor/FirstIce.Split.Editor.csproj";
    private const string PartialOkProjectPath = "Assets/PartialUnity/FirstIce.Partial.Ok.csproj";
    private const string PartialFailProjectPath = "Assets/PartialUnity/FirstIce.Partial.Fail.csproj";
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

        CreateSplitDirectoryFixture();
        CreatePartiallyUnevaluatedFixture();

        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, RuntimeProjectPath));
        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, EditorProjectPath));
        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, SplitRuntimeProjectPath));
        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, SplitEditorProjectPath));
        RunDotnet(_fixtureRoot, "build", Path.Combine(_fixtureRoot, PartialOkProjectPath));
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
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game", ["Assets/Unity"], reverseOrder);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("FirstIce.Game.Editor"));
            Assert.That(preparation.FallbackReason, Is.Null);
        });
    }

    [Test]
    public void MethodBodyEvidence_UsesEvaluatedCompileOwnerForOverlappingNamespace()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game", ["Assets/Unity"], false);
        var baselineCandidates = new List<ArchitectureBaselineCandidate>();
        var executionContext = new ArchitectureContractExecutionContext(
            "no-editor-api", "no-editor-api", Array.Empty<ArchitectureIgnoredViolation>(),
            enableUnmatchedIgnoreTracking: true, contractGroup: "strict_method_body",
            baselineCandidates: baselineCandidates);

        var violations = ArchitectureSourceScanner.FindMethodBodyViolationsWithObserver(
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
            Assert.That(evidenceAssemblies, Is.EqualTo(["FirstIce.Game.Editor"]),
                "Method-body evidence must carry the evaluated compile owner, not the first same-directory project.");
        });
    }

    [Test]
    public void Prepare_LinkedFileInBothProjects_ReportsAmbiguityWithoutInventingAnOwner()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Game.Linked", ["Assets"], false);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("multiple evaluated project compile inventories"));
        });
    }

    [Test]
    public void Prepare_FileAbsentFromAllCompileInventories_ReportsMissingOwnershipWithoutInventingAnOwner()
    {
        ArchitectureMethodBodyPreparation preparation = Prepare("FirstIce.Orphans", ["Assets/Unity"], false);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("contain none of this contract's source files"));
        });
    }

    [Test]
    public void Prepare_SharedFileInsideRuntimeDirectoryIncludedByBoth_ReportsAmbiguity()
    {
        ArchitectureDiscoveredProject runtime = new(SplitRuntimeProjectPath, "FirstIce.Split.Runtime", _targetFrameworks);
        ArchitectureDiscoveredProject editor = new(SplitEditorProjectPath, "FirstIce.Split.Editor", _targetFrameworks);

        ArchitectureMethodBodyPreparation preparation = PrepareWithProjects(
            "FirstIce.Split.Shared", ["Assets/Split/Runtime"], [runtime, editor]);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("shared by multiple evaluated project compile inventories"));
        });
    }

    [Test]
    public void Prepare_LinkedFileInsideRuntimeDirectoryOwnedOnlyByEditor_UsesEditorOwner()
    {
        ArchitectureDiscoveredProject runtime = new(SplitRuntimeProjectPath, "FirstIce.Split.Runtime", _targetFrameworks);
        ArchitectureDiscoveredProject editor = new(SplitEditorProjectPath, "FirstIce.Split.Editor", _targetFrameworks);

        ArchitectureMethodBodyPreparation preparation = PrepareWithProjects(
            "FirstIce.Split.LinkedFromRuntime", ["Assets/Split/Runtime"], [editor, runtime]);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo("FirstIce.Split.Editor"));
            Assert.That(preparation.FallbackReason, Is.Null);
        });
    }

    [TestCase("Debug", "FirstIce.Split.Runtime")]
    [TestCase("Release", "FirstIce.Split.Editor")]
    public void Prepare_ConditionalCompileItems_FollowTheAnalysedConfiguration(
        string configuration, string expectedOwner)
    {
        ArchitectureDiscoveredProject runtime = new(SplitRuntimeProjectPath, "FirstIce.Split.Runtime", _targetFrameworks);
        ArchitectureDiscoveredProject editor = new(SplitEditorProjectPath, "FirstIce.Split.Editor", _targetFrameworks);

        ArchitectureMethodBodyPreparation preparation = PrepareWithProjects(
            "FirstIce.Split.ConfigScope", ["Assets/Split/Runtime"], [runtime, editor], configuration);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.EqualTo(expectedOwner));
            Assert.That(preparation.FallbackReason, Is.Null);
        });
    }

    [Test]
    public void Prepare_PartiallyUnevaluatedCompilerInventories_DoNotClaimAUniqueOwner()
    {
        ArchitectureDiscoveredProject ok = new(PartialOkProjectPath, "FirstIce.Partial.Ok", _targetFrameworks);
        ArchitectureDiscoveredProject fail = new(PartialFailProjectPath, "FirstIce.Partial.Fail", _targetFrameworks);

        ArchitectureMethodBodyPreparation preparation = PrepareWithProjects(
            "FirstIce.Partial", ["Assets/PartialUnity"], [ok, fail]);

        Assert.Multiple(() =>
        {
            Assert.That(preparation.SourceAssemblyHint, Is.Null);
            Assert.That(preparation.FallbackReason, Does.Contain("cannot be verified"));
        });
    }

    private ArchitectureMethodBodyPreparation Prepare(
        string layerNamespace,
        string[] sourceRoots,
        bool reverseOrder)
    {
        ArchitectureDiscoveredProject runtime = new(RuntimeProjectPath, "FirstIce.Game", _targetFrameworks);
        ArchitectureDiscoveredProject editor = new(EditorProjectPath, "FirstIce.Game.Editor", _targetFrameworks);
        ArchitectureDiscoveredProject[] projects = reverseOrder ? [editor, runtime] : [runtime, editor];
        return PrepareWithProjects(layerNamespace, sourceRoots, projects);
    }

    private ArchitectureMethodBodyPreparation PrepareWithProjects(
        string layerNamespace,
        string[] sourceRoots,
        ArchitectureDiscoveredProject[] projects,
        string buildConfiguration = "Debug")
    {
        var projectDiscovery = new ProjectDiscoveryResult(
            Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<ArchitectureProjectDiscoveryDiagnostic>())
        {
            DiscoveredProjects = projects,
        };

        BenchmarkWorkObserver observer = new();
        using ArchitectureMethodBodyPreparationCache cache = new();
        return cache.Prepare(
            _fixtureRoot,
            new ArchitectureLayer { Namespace = layerNamespace },
            sourceRoots,
            preprocessorSymbols: null,
            projectDiscovery,
            buildConfiguration,
            cancellationToken: CancellationToken.None,
            benchmarkWorkObserver: observer);
    }

    private void CreateSplitDirectoryFixture()
    {
        string splitRoot = Path.Combine(_fixtureRoot, "Assets", "Split");
        string runtime = Path.Combine(splitRoot, "Runtime");
        string editor = Path.Combine(splitRoot, "Editor");
        Directory.CreateDirectory(runtime);
        Directory.CreateDirectory(editor);

        File.WriteAllText(Path.Combine(splitRoot, "Directory.Build.props"), """
            <Project>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Split.Runtime'">
                <BaseIntermediateOutputPath>obj-runtime/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-runtime/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-runtime/</BaseOutputPath>
              </PropertyGroup>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Split.Editor'">
                <BaseIntermediateOutputPath>obj-editor/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-editor/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-editor/</BaseOutputPath>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(runtime, "FirstIce.Split.Runtime.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>FirstIce.Split.Runtime</AssemblyName>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Shared.cs" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Debug'">
                <Compile Include="ConfigScoped.cs" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(editor, "FirstIce.Split.Editor.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>FirstIce.Split.Editor</AssemblyName>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="EditorOwned.cs" />
                <Compile Include="../Runtime/Shared.cs" Link="Shared.cs" />
                <Compile Include="../Runtime/LinkedFromRuntime.cs" Link="LinkedFromRuntime.cs" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <Compile Include="../Runtime/ConfigScoped.cs" Link="ConfigScoped.cs" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(runtime, "Shared.cs"), """
            namespace FirstIce.Split.Shared;

            public static class Shared
            {
                public static void Build() => System.Console.WriteLine("physical runtime dir, compiled by both projects");
            }
            """);

        File.WriteAllText(Path.Combine(runtime, "LinkedFromRuntime.cs"), """
            namespace FirstIce.Split.LinkedFromRuntime;

            public static class LinkedFromRuntime
            {
                public static void Build() => System.Console.WriteLine("physical runtime dir, linked only by editor");
            }
            """);

        File.WriteAllText(Path.Combine(runtime, "ConfigScoped.cs"), """
            namespace FirstIce.Split.ConfigScope;

            public static class ConfigScoped
            {
                public static void Build() { }
            }
            """);

        File.WriteAllText(Path.Combine(editor, "EditorOwned.cs"), """
            namespace FirstIce.Split.EditorOnly;

            public static class EditorOwned
            {
                public static void Build() { }
            }
            """);
    }

    private void CreatePartiallyUnevaluatedFixture()
    {
        string directory = Path.Combine(_fixtureRoot, "Assets", "PartialUnity");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), """
            <Project>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Partial.Ok'">
                <BaseIntermediateOutputPath>obj-ok/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-ok/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-ok/</BaseOutputPath>
              </PropertyGroup>
              <PropertyGroup Condition="'$(MSBuildProjectName)' == 'FirstIce.Partial.Fail'">
                <BaseIntermediateOutputPath>obj-fail/</BaseIntermediateOutputPath>
                <MSBuildProjectExtensionsPath>obj-fail/</MSBuildProjectExtensionsPath>
                <BaseOutputPath>bin-fail/</BaseOutputPath>
              </PropertyGroup>
            </Project>
            """);

        foreach ((string projectName, string assemblyName) in new[]
        {
            ("FirstIce.Partial.Ok", "FirstIce.Partial.Ok"),
            ("FirstIce.Partial.Fail", "FirstIce.Partial.Fail"),
        })
        {
            File.WriteAllText(Path.Combine(directory, $"{projectName}.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>{{assemblyName}}</AssemblyName>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="PartialShared.cs" />
                  </ItemGroup>
                </Project>
                """);
        }

        File.WriteAllText(Path.Combine(directory, "PartialShared.cs"), """
            namespace FirstIce.Partial;

            public static class PartialShared
            {
                public static void Build() => System.Console.WriteLine("shared by restored and unrestored projects");
            }
            """);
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
