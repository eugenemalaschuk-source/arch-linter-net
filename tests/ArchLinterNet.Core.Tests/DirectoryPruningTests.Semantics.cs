using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Issue #1133 semantic-equivalence regressions: original enumeration order under an input budget,
// disappearing child directories, and the three callers' differing reparse-point behavior.
public sealed partial class DirectoryPruningTests
{
    [Test]
    public void TraversalOrder_MatchesOriginalBreadthFirstEnumeratorWithAndWithoutPruning()
    {
        using PruningFixture fixture = new();
        fixture.Write("A/a.cs", "namespace Fixture; public class A {} ");
        fixture.Write("A/sub/deep.cs", "namespace Fixture; public class Deep {} ");
        fixture.Write("B/b.cs", "namespace Fixture; public class B {} ");
        fixture.Write("bin/excluded.cs", "namespace Fixture; public class Excluded {} ");
        string projectDirectory = fixture.ProjectDirectory;

        IEnumerable<string> original = Directory
            .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(projectDirectory, path).Split(Path.DirectorySeparatorChar).Contains("bin"));
        IEnumerable<string> pruned = ExcludedSubtreeEnumeration.EnumerateFiles(
            projectDirectory, "*.cs",
            directory => string.Equals(Path.GetFileName(directory), "bin", StringComparison.OrdinalIgnoreCase));

        Assert.That(pruned, Is.EqualTo(original));

        IEnumerable<string> originalAll = Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories);
        IEnumerable<string> prunedAll = ExcludedSubtreeEnumeration.EnumerateFiles(projectDirectory, "*.cs", _ => false);
        Assert.That(prunedAll, Is.EqualTo(originalAll));
    }

    [Test]
    public void Manifest_BudgetExhaustion_UsesOriginalBreadthFirstOrder()
    {
        using PruningFixture fixture = new();
        for (int index = 0; index < 9996; index++)
        {
            fixture.Write($"A/File{index:0000}.cs", $"namespace Fixture.A; public class F{index} {{}}");
        }
        for (int index = 0; index < 3; index++)
        {
            fixture.Write($"B/File{index}.cs", $"namespace Fixture.B; public class F{index} {{}}");
        }
        for (int index = 0; index < 3; index++)
        {
            fixture.Write($"A/sub/Sub{index}.cs", $"namespace Fixture.Sub; public class S{index} {{}}");
        }

        // BFS accepts files from the depth-1 B directory before files from the depth-2 A/sub
        // directory; the old DFS walk did the opposite and produced a different manifest digest.
        EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(
            fixture.ProjectPath, fixture.Root, cancellationToken: CancellationToken.None);
        bool hasBreadthFirstInput = manifest.Inputs.Any(input => input.Contains("/B/", StringComparison.Ordinal));
        bool hasDepthFirstOnlyInput = manifest.Inputs.Any(input => input.Contains("/sub/", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(manifest.IneligibilityReasons, Does.Contain("input-count-budget-exhausted"));
            Assert.That(manifest.Inputs.Count, Is.EqualTo(10_004)); // 10,000 budgeted inputs + 4 context values
            Assert.That(hasBreadthFirstInput, Is.True);
            Assert.That(hasDepthFirstOnlyInput, Is.False);
        });
    }

    [Test]
    public void DisappearingChildDirectory_IsSkippedWithoutSuppressingOtherAccessErrors()
    {
        FakeArchitectureFileSystem inner = new();
        inner.AddDirectory("/repo/src");
        inner.AddDirectory("/repo/src/Gone");
        inner.AddDirectory("/repo/src/Kept");
        inner.AddFile("/repo/src/Kept/Visible.cs", "namespace Fixture; public class V {} ", DateTime.UtcNow);
        FaultInjectingFileSystem fileSystem = new(inner, "/repo/src/Gone");
        string projectDirectory = "/repo/src";

        var files = ExcludedSubtreeEnumeration
            .EnumerateFiles(projectDirectory, "*.cs", _ => false, fileSystem)
            .ToList();
        Assert.That(files, Is.EqualTo(["/repo/src/Kept/Visible.cs"]));

        FaultInjectingFileSystem accessDenied = new(inner, "/repo/src/Kept", new UnauthorizedAccessException("denied"));
        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            _ = ExcludedSubtreeEnumeration
                .EnumerateFiles(projectDirectory, "*.cs", _ => false, accessDenied)
                .ToList();
        });
    }

    [Test]
    public void Manifest_MixedCaseExtension_MatchesPlatformEnumeration()
    {
        using PruningFixture fixture = new();
        // Distinct base names are essential: on macOS/Windows "Player.cs", "Player.CS" and
        // "Player.Cs" would be the same physical file overwritten three times.
        fixture.Write("PlayerLower.cs", "namespace Fixture; public class A {} ");
        fixture.Write("PlayerUpper.CS", "namespace Fixture; public class B {} ");
        fixture.Write("PlayerMixed.Cs", "namespace Fixture; public class C {} ");
        string projectDirectory = fixture.ProjectDirectory;
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;

        // Ground truth uses the exact EnumerationOptions the original collector passed to
        // Directory.EnumerateFiles. Platform-default matching is case-insensitive on macOS/iOS/
        // tvOS/Windows and case-sensitive elsewhere; the pruned collector must accept exactly the
        // same source set on every host instead of hard-coding Windows as the only such platform.
        EnumerationOptions originalOptions = new()
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        HashSet<string> expectedSources = Directory
            .EnumerateFiles(projectDirectory, "*.cs", originalOptions)
            .Select(path => FileInput(repositoryRoot, path))
            .ToHashSet(StringComparer.Ordinal);
        EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(projectPath, repositoryRoot);
        string[] actualSources = manifest.Inputs
            .Where(input => input.StartsWith("file:", StringComparison.Ordinal)
                            && input.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(expectedSources.Count, Is.GreaterThanOrEqualTo(1));
            Assert.That(actualSources, Is.EquivalentTo(expectedSources));
            Assert.That(manifest.IneligibilityReasons, Does.Not.Contain("missing-input"));
        });
    }

    [Test]
    public void SymlinkedAllowedDirectory_HasherFollowsManifestSkipsDiscoveryFollows()
    {
        using PruningFixture fixture = new();
        string outside = Path.Combine(fixture.Root, "external");
        Directory.CreateDirectory(outside);
        string target = Path.Combine(outside, "Linked.cs");
        File.WriteAllText(target,
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"LinkedDirFriend\")]");
        string baseline = HashWithVisits(fixture, out _, out _);
        string link = Path.Combine(fixture.ProjectDirectory, "Plugins", "Link");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!TryCreateDirectoryLink(link, outside)) return;
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;
        string logicalInput = FileInput(repositoryRoot, Path.Combine(link, "Linked.cs"));

        string afterLink = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot);
        File.WriteAllText(target,
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"LinkedDirFriend\")] public class Changed {} ");
        string afterTargetChange = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot);
        EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(projectPath, repositoryRoot);
        DiscoveredProjectFile parsed = ArchitectureProjectFileParser.Parse(projectPath, ArchitectureFileSystem.Real, null);

        Assert.Multiple(() =>
        {
            Assert.That(afterLink, Is.Not.EqualTo(baseline));
            Assert.That(afterTargetChange, Is.Not.EqualTo(afterLink));
            Assert.That(manifest.Inputs, Does.Not.Contain(logicalInput));
            Assert.That(manifest.IneligibilityReasons, Does.Not.Contain("symlink-input-unverified"));
            Assert.That(parsed.FriendAssemblies.Select(entry => entry.AssemblyName), Does.Contain("LinkedDirFriend"));
        });
    }

    [Test]
    public void SymlinkedSourceFile_HasherIncludesManifestRejectsDiscoveryReads()
    {
        using PruningFixture fixture = new();
        string outside = Path.Combine(fixture.Root, "external");
        Directory.CreateDirectory(outside);
        string target = Path.Combine(outside, "Target.cs");
        File.WriteAllText(target,
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"LinkedFileFriend\")]");
        string baseline = HashWithVisits(fixture, out _, out _);
        string link = Path.Combine(fixture.ProjectDirectory, "Linked.cs");
        if (!TryCreateFileLink(link, target)) return;
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;
        string logicalInput = FileInput(repositoryRoot, link);

        string afterLink = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot);
        File.WriteAllText(target,
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"LinkedFileFriend\")] public class Changed {} ");
        string afterTargetChange = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot);
        EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(projectPath, repositoryRoot);
        File.WriteAllText(projectPath,
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Compile Include=\"Linked.cs\" /></ItemGroup></Project>");
        EvaluatedBuildInputManifestV1 explicitManifest = EvaluatedBuildInputManifestCollector.Collect(projectPath, repositoryRoot);
        DiscoveredProjectFile parsed = ArchitectureProjectFileParser.Parse(fixture.ProjectPath, ArchitectureFileSystem.Real, null);

        Assert.Multiple(() =>
        {
            Assert.That(afterLink, Is.Not.EqualTo(baseline));
            Assert.That(afterTargetChange, Is.Not.EqualTo(afterLink));
            Assert.That(manifest.Inputs, Does.Not.Contain(logicalInput));
            Assert.That(manifest.IneligibilityReasons, Does.Not.Contain("symlink-input-unverified"));
            Assert.That(explicitManifest.Inputs, Does.Not.Contain(logicalInput));
            Assert.That(explicitManifest.IneligibilityReasons, Does.Contain("symlink-input-unverified"));
            Assert.That(parsed.FriendAssemblies.Select(entry => entry.AssemblyName), Does.Contain("LinkedFileFriend"));
        });
    }

    [Test]
    public void SymlinkEscapingRepository_IsNeverAManifestInput()
    {
        using PruningFixture fixture = new();
        string outsideRoot = Path.Combine(Path.GetTempPath(), "arch-linter-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideRoot);
        try
        {
            File.WriteAllText(Path.Combine(outsideRoot, "Escape.cs"),
                "namespace Outside; public class Escape {} ");
            string link = Path.Combine(fixture.ProjectDirectory, "External");
            if (!TryCreateDirectoryLink(link, outsideRoot)) return;

            EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(
                fixture.ProjectPath, fixture.Root);
            string logicalInput = FileInput(fixture.Root, Path.Combine(link, "Escape.cs"));
            string physicalInput = FileInput(fixture.Root, Path.Combine(outsideRoot, "Escape.cs"));

            Assert.Multiple(() =>
            {
                Assert.That(manifest.Inputs, Does.Not.Contain(logicalInput));
                Assert.That(manifest.Inputs, Does.Not.Contain(physicalInput));
            });
        }
        finally
        {
            if (Directory.Exists(outsideRoot)) Directory.Delete(outsideRoot, recursive: true);
        }
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Ignore($"Directory symlinks are unavailable here: {ex.Message}");
            return false;
        }
    }

    private static bool TryCreateFileLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Ignore($"File symlinks are unavailable here: {ex.Message}");
            return false;
        }
    }
}
