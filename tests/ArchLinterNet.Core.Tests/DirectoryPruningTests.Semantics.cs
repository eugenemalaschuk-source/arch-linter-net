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
    public void DirectoryGoneDuringEnumeration_PropagatesAfterPartialResults()
    {
        FakeArchitectureFileSystem inner = new();
        inner.AddDirectory("/repo/src");
        ThrowsAfterPartialReadFileSystem fileSystem = new(inner);
        string projectDirectory = "/repo/src";

        // Two files are read successfully, then the enumerator fails while still open. The
        // platform enumerator propagates that read error; pruning must never convert the already
        // partial result into a successful, cache-eligible manifest/fingerprint.
        Assert.Throws<DirectoryNotFoundException>(() =>
        {
            _ = ExcludedSubtreeEnumeration
                .EnumerateFiles(projectDirectory, "*.cs", _ => false, fileSystem)
                .ToList();
        });
        Assert.That(fileSystem.FilesYielded, Is.EqualTo(2));
    }

    [Test]
    public void MissingRootDirectory_ThrowsLikeTheOriginalRecursiveEnumerator()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-missing-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // The platform enumerator opens the root when it is first enumerated; the pruned
            // walker does the same inside its lazy walk. Deleting the root between construction
            // and enumeration must therefore throw for both, never yield an empty/partial result.
            Directory.Delete(root);

            Assert.Multiple(() =>
            {
                Assert.Throws<DirectoryNotFoundException>(() =>
                {
                    _ = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).ToList();
                });
                Assert.Throws<DirectoryNotFoundException>(() =>
                {
                    _ = ExcludedSubtreeEnumeration.EnumerateFiles(root, "*.cs", _ => false).ToList();
                });
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void MissingRootDirectory_ThroughFileSystemSeam_ThrowsLikeThePlatformEnumerator()
    {
        FakeArchitectureFileSystem inner = new();
        inner.AddDirectory("/repo/src");
        FaultInjectingFileSystem fileSystem = new(inner, "/repo/src");

        Assert.Throws<DirectoryNotFoundException>(() =>
        {
            _ = ExcludedSubtreeEnumeration
                .EnumerateFiles("/repo/src", "*.cs", _ => false, fileSystem)
                .ToList();
        });
    }

    [Test]
    public void Manifest_RootDisappearsAfterProjectRead_ThrowsInsteadOfReturningPartialManifest()
    {
        using PruningFixture fixture = new();
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;
        string projectDirectory = fixture.ProjectDirectory;
        bool deleted = false;

        // The csproj has already been read when onDirectoryVisited fires for the project root.
        // Removing the directory at that point reproduces the race where the original recursive
        // enumerator threw DirectoryNotFoundException; the collector must fail closed rather than
        // silently produce a manifest missing its source inputs.
        Assert.Throws<DirectoryNotFoundException>(() =>
            EvaluatedBuildInputManifestCollector.Collect(
                projectPath, repositoryRoot, null, null, null, null,
                visited =>
                {
                    if (deleted || !string.Equals(visited, projectDirectory, StringComparison.Ordinal)) return;
                    deleted = true;
                    Directory.Delete(projectDirectory, recursive: true);
                },
                null, CancellationToken.None));
        Assert.That(deleted, Is.True);
    }

    [Test]
    public void Hasher_RootDisappearsAfterProjectRead_ThrowsInsteadOfReturningPartialFingerprint()
    {
        using PruningFixture fixture = new();
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;
        string projectDirectory = fixture.ProjectDirectory;
        bool deleted = false;

        Assert.Throws<DirectoryNotFoundException>(() =>
            BuildStateCanonicalHasher.ComputeBuildInputFingerprint(
                projectPath, repositoryRoot,
                visited =>
                {
                    if (deleted || !string.Equals(visited, projectDirectory, StringComparison.Ordinal)) return;
                    deleted = true;
                    Directory.Delete(projectDirectory, recursive: true);
                },
                null, CancellationToken.None));
        Assert.That(deleted, Is.True);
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

    // Yields two files from an already-open directory and then fails with DirectoryNotFoundException
    // on a later MoveNext, which the platform enumerator propagates as a read error.
    private sealed class ThrowsAfterPartialReadFileSystem(IArchitectureFileSystem inner) : IArchitectureFileSystem
    {
        public int FilesYielded { get; private set; }

        public bool FileExists(string path) => inner.FileExists(path);
        public string ReadAllText(string path) => inner.ReadAllText(path);
        public IEnumerable<string> ReadLines(string path) => inner.ReadLines(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);
        public string GetCurrentDirectory() => inner.GetCurrentDirectory();

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            return inner.EnumerateDirectories(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            return Files(path);
        }

        private IEnumerable<string> Files(string path)
        {
            yield return path + "/One.cs";
            FilesYielded++;
            yield return path + "/Two.cs";
            FilesYielded++;
            throw new DirectoryNotFoundException("simulated disappearance while reading an open directory");
        }
    }

    // Simulates a sibling directory disappearing between discovery and opening. Only the selected
    // exception is injected; all other enumeration behavior is delegated to the in-memory file
    // system so the test stays deterministic on every host.
    private sealed class FaultInjectingFileSystem(
        IArchitectureFileSystem inner,
        string failingDirectory,
        Exception? failure = null) : IArchitectureFileSystem
    {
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
            ThrowIfFailing(path);
            return inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            ThrowIfFailing(path);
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

        private void ThrowIfFailing(string path)
        {
            if (!string.Equals(path, failingDirectory, StringComparison.Ordinal)) return;
            throw failure ?? new DirectoryNotFoundException($"Simulated missing directory '{path}'.");
        }
    }
}
