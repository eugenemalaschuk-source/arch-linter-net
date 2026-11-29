using System.Runtime.Versioning;
using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Issue #1133: excluded subtrees must be rejected at directory entry instead of after a full
// recursive walk. These tests use deterministic visit counts (never wall-clock assertions) to
// prove the work is bounded, and digest/input assertions to prove the accepted input set is exact.
[TestFixture]
public sealed partial class DirectoryPruningTests
{
    [Test]
    public void Hasher_DeepTopLevelExcludedSubtree_HasConstantTraversalAndStableFingerprint()
    {
        using PruningFixture fixture = new();
        string empty = HashWithVisits(fixture, out List<string> emptyDirectories, out long emptyFiles);

        fixture.Write("bin/Debug/Root.cs", "namespace Fixture; public class Excluded {} ");
        string small = HashWithVisits(fixture, out List<string> smallDirectories, out long smallFiles);

        for (int index = 0; index < 400; index++)
        {
            fixture.Write($"bin/Debug/Deep/Group{index / 20}/File{index}.cs",
                $"namespace Fixture.Excluded; public class E{index} {{}}");
        }

        string large = HashWithVisits(fixture, out List<string> largeDirectories, out long largeFiles);

        Assert.Multiple(() =>
        {
            Assert.That(small, Is.EqualTo(empty));
            Assert.That(large, Is.EqualTo(empty));
            Assert.That(smallDirectories, Is.EqualTo(emptyDirectories));
            Assert.That(largeDirectories, Is.EqualTo(emptyDirectories));
            Assert.That(smallFiles, Is.EqualTo(emptyFiles));
            Assert.That(largeFiles, Is.EqualTo(emptyFiles));
            Assert.That(largeDirectories.Any(IsUnderTopLevelBuildOutput), Is.False);
        });
    }

    [Test]
    public void Hasher_NestedBuildOutputDirectory_RemainsAnInput()
    {
        using PruningFixture fixture = new();
        string before = HashWithVisits(fixture, out _, out _);

        fixture.Write("src/Feature/bin/Local.cs", "namespace Fixture; public class NestedBin {} ");
        string withNestedBin = HashWithVisits(fixture, out _, out _);
        fixture.Write("src/Feature/obj/Local.cs", "namespace Fixture; public class NestedObj {} ");
        string withNestedObj = HashWithVisits(fixture, out List<string> directories, out _);
        string projectDirectory = fixture.ProjectDirectory;

        Assert.Multiple(() =>
        {
            Assert.That(withNestedBin, Is.Not.EqualTo(before));
            Assert.That(withNestedObj, Is.Not.EqualTo(withNestedBin));
            Assert.That(directories.Any(path => IsNestedBuildOutput(projectDirectory, path)), Is.True);
        });
    }

    [Test]
    public void Manifest_DeepTopLevelExcludedSubtree_HasConstantTraversalAndStableInputs()
    {
        using PruningFixture fixture = new();
        EvaluatedBuildInputManifestV1 empty = CollectWithVisits(fixture, out List<string> emptyDirectories, out long emptyFiles);

        fixture.Write("obj/Debug/Root.cs", "namespace Fixture; public class Excluded {} ");
        for (int index = 0; index < 400; index++)
        {
            fixture.Write($"obj/Debug/Deep/Group{index / 20}/File{index}.cs",
                $"namespace Fixture.Excluded; public class E{index} {{}}");
        }

        EvaluatedBuildInputManifestV1 large = CollectWithVisits(fixture, out List<string> largeDirectories, out long largeFiles);
        string projectInput = FileInput(fixture.Root, fixture.ProjectPath);
        string classInput = FileInput(fixture.Root, Path.Combine(fixture.ProjectDirectory, "Class1.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(large.Digest, Is.EqualTo(empty.Digest));
            Assert.That(large.Eligibility, Is.EqualTo(empty.Eligibility));
            Assert.That(large.IneligibilityReasons, Is.EqualTo(empty.IneligibilityReasons));
            Assert.That(large.Inputs, Is.EqualTo(empty.Inputs));
            Assert.That(large.Inputs, Is.EquivalentTo(
            [
                "context:configuration", "context:targetFramework", "context:platform",
                "context:runtimeIdentifier", "sdk", projectInput, classInput
            ]));
            Assert.That(largeDirectories, Is.EqualTo(emptyDirectories));
            Assert.That(largeFiles, Is.EqualTo(emptyFiles));
            Assert.That(largeDirectories.Any(IsUnderTopLevelBuildOutput), Is.False);
        });
    }

    [Test]
    public void Manifest_NestedBuildOutputDirectory_RemainsAnInput()
    {
        using PruningFixture fixture = new();
        EvaluatedBuildInputManifestV1 before = CollectWithVisits(fixture, out _, out _);

        string nested = fixture.Write("src/Feature/bin/Local.cs", "namespace Fixture; public class Nested {} ");
        EvaluatedBuildInputManifestV1 after = CollectWithVisits(fixture, out List<string> directories, out _);
        string nestedInput = FileInput(fixture.Root, nested);
        string projectDirectory = fixture.ProjectDirectory;

        Assert.Multiple(() =>
        {
            Assert.That(after.Digest, Is.Not.EqualTo(before.Digest));
            Assert.That(after.Inputs, Does.Contain(nestedInput));
            Assert.That(after.Eligibility, Is.EqualTo(CacheEligibility.VerifiedCacheEligible));
            Assert.That(directories.Any(path => IsNestedBuildOutput(projectDirectory, path)), Is.True);
        });
    }

    [Test]
    public void Discovery_AnySegmentRule_PrunesAllBuildOutputSegmentsButKeepsAllowedSources()
    {
        using PruningFixture fixture = new();
        fixture.Write("Allowed/Visible.cs",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"VisibleFriend\")]");
        fixture.Write("src/Feature/bin/HiddenBin.cs",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"HiddenBinFriend\")]");
        fixture.Write("obj/HiddenObj.cs",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"HiddenObjFriend\")]");

        RecordingFileSystem fileSystem = new(ArchitectureFileSystem.Real);
        DiscoveredProjectFile parsed = ArchitectureProjectFileParser.Parse(
            fixture.ProjectPath, fileSystem, benchmarkWorkObserver: null);
        IReadOnlyList<string> friends = parsed.FriendAssemblies.Select(entry => entry.AssemblyName).ToArray();

        fileSystem.Enumerated.Clear();
        using ArchitectureProjectSourceInventory inventory = new(fileSystem, sourceTextCache: null, benchmarkWorkObserver: null);
        ArchitectureProjectSourceSnapshot snapshot = inventory.BeginProject(fixture.ProjectDirectory);
        string projectDirectory = fixture.ProjectDirectory;
        List<string> enumerated = fileSystem.Enumerated;

        Assert.Multiple(() =>
        {
            Assert.That(friends, Does.Contain("VisibleFriend"));
            Assert.That(friends, Does.Not.Contain("HiddenBinFriend"));
            Assert.That(friends, Does.Not.Contain("HiddenObjFriend"));
            Assert.That(snapshot.FriendAssemblies.Select(entry => entry.AssemblyName), Is.EquivalentTo(friends));
            Assert.That(enumerated.Any(path => HasBuildOutputSegment(projectDirectory, path)), Is.False);
            Assert.That(enumerated.Any(path => path.Contains("Hidden", StringComparison.Ordinal)), Is.False);
        });
    }

    [Test]
    [UnsupportedOSPlatform("windows")]
    public void Hasher_InaccessibleDirectory_KeepsOriginalErrorBehaviorForAllowedAndExcludedTrees()
    {
        using PruningFixture fixture = new();
        if (OperatingSystem.IsWindows()) Assert.Ignore("Unix directory modes are needed for this case.");

        string baseline = HashWithVisits(fixture, out _, out _);
        string lockedAllowed = fixture.Write("Locked/Hidden.cs", "namespace Fixture; public class Hidden {} ");
        string lockedExcluded = fixture.Write("bin/Locked/Hidden.cs", "namespace Fixture; public class Excluded {} ");
        string allowedDirectory = Path.GetDirectoryName(lockedAllowed)!;
        string excludedDirectory = Path.GetDirectoryName(lockedExcluded)!;
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;

        try
        {
            File.SetUnixFileMode(allowedDirectory, UnixFileMode.None);
            File.SetUnixFileMode(excludedDirectory, UnixFileMode.None);
            if (!ThrowsOnEnumeration(allowedDirectory))
            {
                Assert.Ignore("This account can read mode-000 directories; error path is not exercisable.");
            }

            Assert.Throws<UnauthorizedAccessException>(() =>
                BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot));

            // Accepted #1133 contract exception: an excluded directory is never entered, so its
            // access error cannot surface. Remove the now-readable allowed file so the only
            // remaining difference is the excluded tree.
            File.SetUnixFileMode(allowedDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Delete(lockedAllowed);
            Directory.Delete(allowedDirectory);
            Assert.That(
                BuildStateCanonicalHasher.ComputeBuildInputFingerprint(projectPath, repositoryRoot),
                Is.EqualTo(baseline));
        }
        finally
        {
            UnixFileMode restorable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                      | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                                      | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            if (Directory.Exists(allowedDirectory)) File.SetUnixFileMode(allowedDirectory, restorable);
            if (Directory.Exists(excludedDirectory)) File.SetUnixFileMode(excludedDirectory, restorable);
            if (File.Exists(lockedExcluded)) File.Delete(lockedExcluded);
        }
    }

    private static bool ThrowsOnEnumeration(string directory)
    {
        try
        {
            _ = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToArray();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    [Test]
    public void Manifest_PreCancelledToken_ThrowsBeforeAnyDirectoryIsVisited()
    {
        using PruningFixture fixture = new();
        using CancellationTokenSource cts = new();
        cts.Cancel();
        string projectPath = fixture.ProjectPath;
        string repositoryRoot = fixture.Root;
        CancellationToken token = cts.Token;
        List<string> directories = [];
        List<string> files = [];

        Assert.Throws<OperationCanceledException>(() =>
            EvaluatedBuildInputManifestCollector.Collect(
                projectPath, repositoryRoot, null, null, null, null,
                directories.Add, files.Add, token));

        Assert.Multiple(() =>
        {
            Assert.That(directories, Is.Empty);
            Assert.That(files, Is.Empty);
        });
    }

    [Test]
    public void Manifest_SymlinkedTopLevelBuildOutput_KeepsReparsePointSemantics()
    {
        using PruningFixture fixture = new();
        string outside = Path.Combine(fixture.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Hidden.cs"),
            "namespace Fixture; public class Hidden {} ");
        string link = Path.Combine(fixture.ProjectDirectory, "bin");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Ignore($"Directory symlinks are unavailable here: {ex.Message}");
        }

        EvaluatedBuildInputManifestV1 manifest = CollectWithVisits(fixture, out _, out _);
        string physicalInput = FileInput(fixture.Root, Path.Combine(outside, "Hidden.cs"));
        string logicalInput = FileInput(fixture.Root, Path.Combine(link, "Hidden.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(manifest.Inputs, Does.Not.Contain(physicalInput));
            Assert.That(manifest.Inputs, Does.Not.Contain(logicalInput));
            Assert.That(manifest.IneligibilityReasons, Does.Not.Contain("symlink-input-unverified"));
        });
    }

    private static string HashWithVisits(
        PruningFixture fixture, out List<string> directories, out long files)
    {
        List<string> observedDirectories = [];
        long observedFiles = 0;
        string fingerprint = BuildStateCanonicalHasher.ComputeBuildInputFingerprint(
            fixture.ProjectPath, fixture.Root,
            observedDirectories.Add,
            _ => observedFiles++,
            CancellationToken.None);
        directories = observedDirectories;
        files = observedFiles;
        return fingerprint;
    }

    private static EvaluatedBuildInputManifestV1 CollectWithVisits(
        PruningFixture fixture, out List<string> directories, out long files)
    {
        List<string> observedDirectories = [];
        long observedFiles = 0;
        EvaluatedBuildInputManifestV1 manifest = EvaluatedBuildInputManifestCollector.Collect(
            fixture.ProjectPath, fixture.Root, null, null, null, null,
            observedDirectories.Add,
            _ => observedFiles++,
            CancellationToken.None);
        directories = observedDirectories;
        files = observedFiles;
        return manifest;
    }

    private static bool IsUnderTopLevelBuildOutput(string path)
    {
        string[] segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int marker = Array.FindIndex(segments, segment =>
            string.Equals(segment, "Fixture", StringComparison.OrdinalIgnoreCase));
        if (marker < 0 || marker + 1 >= segments.Length) return false;
        string next = segments[marker + 1];
        return string.Equals(next, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(next, "obj", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNestedBuildOutput(string projectDirectory, string path)
    {
        string relative = Path.GetRelativePath(projectDirectory, path);
        string[] segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Length > 2 && segments.Skip(1).Any(segment =>
            string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasBuildOutputSegment(string projectDirectory, string path)
    {
        string relative = Path.GetRelativePath(projectDirectory, path);
        if (relative.StartsWith("..", StringComparison.Ordinal)) return false;
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment =>
            string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static string FileInput(string repositoryRoot, string path)
    {
        return "file:" + Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
    }

    private sealed class PruningFixture : IDisposable
    {
        public PruningFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "arch-linter-pruning-" + Guid.NewGuid().ToString("N"));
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

        public string Write(string relativePath, string content)
        {
            string full = Path.Combine(ProjectDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }

    // Records every enumeration request so the test can assert that no excluded path was even
    // asked about, rather than merely trusting a final input-set comparison.
    private sealed class RecordingFileSystem(IArchitectureFileSystem inner) : IArchitectureFileSystem
    {
        public List<string> Enumerated { get; } = [];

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
            Enumerated.Add(path);
            return inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            Enumerated.Add(path);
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
    }
}
