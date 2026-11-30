using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Issue #1133 file-system error regressions: failures at open, at first lazy MoveNext and
// during an already-started read, plus a missing root after the project has been read.
public sealed partial class DirectoryPruningTests
{
    [Test]
    public void ChildDirectoryFailures_AreToleratedOnlyAtTheOpeningStage()
    {
        FakeArchitectureFileSystem inner = new();
        inner.AddDirectory("/repo/src");
        inner.AddDirectory("/repo/src/Failing");
        inner.AddDirectory("/repo/src/Kept");
        inner.AddFile("/repo/src/Kept/Visible.cs", "namespace Fixture; public class V {} ", DateTime.UtcNow);
        string projectDirectory = "/repo/src";
        string failingDirectory = "/repo/src/Failing";
        string[] expected = ["/repo/src/Kept/Visible.cs"];

        // 1. The child is gone before it is opened: the platform skips it and other children
        // remain enumerated. The synchronous failure is injected at the call boundary.
        Assert.That(
            ExcludedSubtreeEnumeration
                .EnumerateFiles(projectDirectory, "*.cs", _ => false,
                    new FaultInjectingFileSystem(inner, failingDirectory))
                .ToList(),
            Is.EqualTo(expected));

        // 2. A lazy enumerator that opens on its first MoveNext: the same tolerance applies.
        Assert.That(
            ExcludedSubtreeEnumeration
                .EnumerateFiles(projectDirectory, "*.cs", _ => false,
                    new FailingChildFileSystem(inner, failingDirectory, filesBeforeFailure: 0))
                .ToList(),
            Is.EqualTo(expected));

        // 3. The child opens and yields two files, then fails while still open. This is a read
        // error, not a vanished directory: it must propagate instead of producing a partial,
        // cache-eligible result.
        FailingChildFileSystem afterPartialRead = new(inner, failingDirectory, filesBeforeFailure: 2);
        Assert.Throws<DirectoryNotFoundException>(() =>
        {
            _ = ExcludedSubtreeEnumeration
                .EnumerateFiles(projectDirectory, "*.cs", _ => false, afterPartialRead)
                .ToList();
        });
        Assert.That(afterPartialRead.FilesYielded, Is.EqualTo(2));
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


    // Injects a DirectoryNotFoundException into one child directory only. With zero files before
    // failure it models a lazily opened directory; with two it models a failure during an already
    // started read. All other paths are delegated to the in-memory file system.
    private sealed class FailingChildFileSystem(
        IArchitectureFileSystem inner,
        string failingDirectory,
        int filesBeforeFailure) : IArchitectureFileSystem
    {
        public int FilesYielded { get; private set; }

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

        public DateTime GetLastWriteTimeUtc(string path)
        {
            return inner.GetLastWriteTimeUtc(path);
        }

        public string GetCurrentDirectory()
        {
            return inner.GetCurrentDirectory();
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            return inner.EnumerateDirectories(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            return string.Equals(path, failingDirectory, StringComparison.Ordinal)
                ? Files(path)
                : inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        private IEnumerable<string> Files(string path)
        {
            for (int index = 0; index < filesBeforeFailure; index++)
            {
                yield return $"{path}/F{index}.cs";
                FilesYielded++;
            }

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
