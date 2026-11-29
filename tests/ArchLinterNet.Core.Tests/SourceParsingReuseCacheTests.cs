using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Discovery;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

// Deterministic work/semantic assertions for issue #1132. Timing and allocation evidence lives in
// Benchmarking/SourceParsingReuseBenchmarkHarness.cs; these tests never depend on wall-clock time.
[TestFixture]
public sealed partial class SourceParsingReuseTests
{
    [Test]
    public void SnapshotChangedDuringRead_IsNotCached()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        string path = $"{_repositoryRoot}/Type.cs";
        DateTime firstVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime secondVersion = firstVersion.AddMinutes(1);
        inner.AddFile(path, "first", firstVersion);
        MutatingReadFileSystem fileSystem = new(inner, path, "second", secondVersion);

        ArchitectureSourceTextCache cache = new(fileSystem);
        BenchmarkWorkObserver observer = new();
        Assert.That(cache.GetOrRead(path, observer), Is.EqualTo("second"));
        Assert.That(observer.SourceTextCacheMisses, Is.EqualTo(2),
            "The unstable first read must be retried instead of being published as a snapshot.");
        Assert.That(cache.TryGet(path, out string cached), Is.True);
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
        ArchitectureSourceTextCache cache = new(fileSystem);
        var delayed = Task.Run(() => cache.GetOrRead(path));
        Assert.That(fileSystem.FirstReadEntered.Wait(TimeSpan.FromSeconds(10)), Is.True);

        // The second caller publishes a snapshot; a third change then makes that raced entry stale
        // before the delayed caller reaches the cache lock.
        inner.AddFile(path, "second", firstVersion.AddMinutes(1));
        string second = cache.GetOrRead(path);
        inner.AddFile(path, "third", firstVersion.AddMinutes(2));
        fileSystem.ReleaseFirst.Set();

        Assert.That(second, Is.EqualTo("second"));
        Assert.That(delayed.GetAwaiter().GetResult(), Is.EqualTo("third"));
        Assert.That(cache.TryGet(path, out string final), Is.True);
        Assert.That(final, Is.EqualTo("third"));
    }

    [Test]
    public void ContinuouslyChangingFile_ThrowsInsteadOfServingUnconfirmedText()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        string path = $"{_repositoryRoot}/Type.cs";
        AddFile(inner, path, "v0");
        AlwaysChangingReadFileSystem fileSystem = new(inner, path);
        ArchitectureSourceTextCache cache = new(fileSystem);
        Assert.Throws<IOException>(() => cache.GetOrRead(path));
        Assert.That(cache.TryGet(path, out _), Is.False);
    }

    [Test]
    public void CacheLease_HandsOffTheDiscoverySnapshotExactlyOnce()
    {
        ArchitectureSourceTextCache discoveryCache = new();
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
            Is.EqualTo(["First.Friend"]));
        Assert.That(second.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(["Second.Friend"]));
        Assert.That(discovery.Diagnostics.Any(diagnostic =>
                diagnostic.Kind == "stale project build output" && diagnostic.Subject.Contains("Second.csproj")),
            Is.True, "The second project must see the source change in the staleness check.");
        Assert.That(discovery.Diagnostics.Any(diagnostic =>
                diagnostic.Kind == "stale project build output" && diagnostic.Subject.Contains("First.csproj")),
            Is.False);
    }

    [Test]
    public void SameTimestampAndSizeRewrite_IsVisibleToTheNextRun()
    {
        string root = Path.Combine(Path.GetTempPath(), "arch-linter-same-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "Type.cs");
            DateTime stableVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(path, "AAAA");
            File.SetLastWriteTimeUtc(path, stableVersion);

            using ArchitectureSourceTextCache firstRun = new();
            Assert.That(firstRun.GetOrRead(path), Is.EqualTo("AAAA"));

            // Identical length and timestamp: only a new run's fresh cache can observe this change.
            File.WriteAllText(path, "BBBB");
            File.SetLastWriteTimeUtc(path, stableVersion);
            using ArchitectureSourceTextCache secondRun = new();
            Assert.That(secondRun.GetOrRead(path), Is.EqualTo("BBBB"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SourceChangedWhileFactsWereBeingBuilt_IsRetriedBeforeUse()
    {
        FakeArchitectureFileSystem inner = CreateFileSystem();
        DateTime sourceTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime outputTime = sourceTime.AddMinutes(10);
        DateTime changedTime = sourceTime.AddMinutes(20);
        string assemblyInfo = $"{_repositoryRoot}/AssemblyInfo.cs";
        inner.AddFile($"{_repositoryRoot}/Sample.csproj", ProjectFile("Sample"), sourceTime);
        inner.AddFile(assemblyInfo, FriendSource("Old.Friend"), sourceTime);
        inner.AddFile($"{_repositoryRoot}/bin/Debug/net10.0/Sample.dll", string.Empty, outputTime);

        MutateWhileReadingSourceFileSystem fileSystem = new(
            inner, assemblyInfo, FriendSource("New.Friend"), changedTime);
        ProjectDiscoveryResult discovery = new ArchitectureProjectDiscoveryService(fileSystem).ResolveAndApply(
            CreateDocument("Sample.csproj"), _repositoryRoot, resolveAssemblyOutputs: true,
            benchmarkWorkObserver: null, sourceTextCache: null, CancellationToken.None);

        ArchitectureDiscoveredProject project = discovery.DiscoveredProjects.Single();
        Assert.That(project.FriendAssemblies.Select(friend => friend.AssemblyName),
            Is.EqualTo(["New.Friend"]));
        Assert.That(discovery.Diagnostics.Select(diagnostic => diagnostic.Kind),
            Has.Some.EqualTo("stale project build output"),
            "The source change must reach the stale-output check, not just the friend facts.");
    }

    [Test]
    public void UnchangedDirectoryWithAlternatingEnumerationOrder_KeepsOneSnapshot()
    {
        if (!IsCaseSensitiveFileSystem(Path.GetTempPath()))
            Assert.Ignore("Case-only file names are not distinct on this file system.");

        string root = Path.Combine(Path.GetTempPath(), "arch-linter-fingerprint-order-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Type.cs"), "namespace Sample; class A { }");
            File.WriteAllText(Path.Combine(root, "type.cs"), "namespace Sample; class B { }");

            AlternatingEnumerationFileSystem fileSystem = new(ArchitectureFileSystem.Real);
            using ArchitectureProjectSourceInventory inventory = new(fileSystem, sourceTextCache: null,
                benchmarkWorkObserver: null);
            ArchitectureProjectSourceSnapshot first = inventory.BeginProject(root);
            ArchitectureProjectSourceSnapshot second = inventory.BeginProject(root);

            Assert.That(second, Is.SameAs(first), "Enumeration order must not invalidate an unchanged directory.");
            Assert.That(second.FriendAssemblies, Is.Empty);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private abstract class DelegatingFileSystem : IArchitectureFileSystem, IArchitectureSourceFileVersionProvider
    {
        protected abstract IArchitectureFileSystem Inner { get; }

        public virtual ArchitectureSourceFileVersion GetVersion(string path)
        {
            if (Inner is IArchitectureSourceFileVersionProvider provider)
            {
                return provider.GetVersion(path);
            }

            return ArchitectureSourceFileVersion.Read(Inner, path);
        }

        public virtual bool FileExists(string path)
        {
            return Inner.FileExists(path);
        }

        public virtual string ReadAllText(string path)
        {
            return Inner.ReadAllText(path);
        }

        public IEnumerable<string> ReadLines(string path)
        {
            return Inner.ReadLines(path);
        }

        public bool DirectoryExists(string path)
        {
            return Inner.DirectoryExists(path);
        }

        public virtual IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            return Inner.EnumerateFiles(path, searchPattern, searchOption);
        }

        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
        {
            return Inner.EnumerateDirectories(path, searchPattern, searchOption);
        }

        public virtual DateTime GetLastWriteTimeUtc(string path)
        {
            return Inner.GetLastWriteTimeUtc(path);
        }

        public string GetCurrentDirectory()
        {
            return Inner.GetCurrentDirectory();
        }
    }

    private sealed class UnreadableSourceFileSystem(IArchitectureFileSystem inner, string unreadablePath)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        public override string ReadAllText(string path)
        {
            if (string.Equals(
                    NormalizeTestPath(path), NormalizeTestPath(unreadablePath), StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Simulated unreadable source file.");
            }

            return base.ReadAllText(path);
        }
    }

    // Mutates the underlying file while the cache believes a read is in flight, so the bytes and
    // the observed version disagree at the end of that read.
    private sealed class MutatingReadFileSystem(
        FakeArchitectureFileSystem inner, string target, string replacement, DateTime replacementVersion)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private bool _changed;

        public override string ReadAllText(string path)
        {
            if (!_changed
                && string.Equals(NormalizeTestPath(path), NormalizeTestPath(target), StringComparison.OrdinalIgnoreCase))
            {
                _changed = true;
                inner.AddFile(path, replacement, replacementVersion);
            }

            return base.ReadAllText(path);
        }
    }

    // Forces two overlapping cache misses. The first caller captures text before waiting; the
    // second caller can therefore publish an entry that is stale by the time the first resumes.
    private sealed class DelayedReadFileSystem(IArchitectureFileSystem inner, string target) : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private int _readCount;

        public ManualResetEventSlim FirstReadEntered { get; } = new(false);

        public ManualResetEventSlim ReleaseFirst { get; } = new(false);

        public override string ReadAllText(string path)
        {
            string text = base.ReadAllText(path);
            if (string.Equals(NormalizeTestPath(path), NormalizeTestPath(target), StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _readCount) == 1)
            {
                FirstReadEntered.Set();
                ReleaseFirst.Wait(TimeSpan.FromSeconds(10));
            }

            return text;
        }
    }

    private sealed class AlwaysChangingReadFileSystem(FakeArchitectureFileSystem inner, string target)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private DateTime _version = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public override string ReadAllText(string path)
        {
            if (string.Equals(NormalizeTestPath(path), NormalizeTestPath(target), StringComparison.OrdinalIgnoreCase))
            {
                _version = _version.AddMinutes(1);
                inner.AddFile(path, $"v{_version.Minute}", _version);
            }

            return base.ReadAllText(path);
        }
    }

    private sealed class MutateOnSecondProjectFileSystem(
        FakeArchitectureFileSystem inner, string targetProject, string sourcePath, string newContent, DateTime newVersion)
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
                inner.AddFile(sourcePath, newContent, newVersion);
            }

            return base.FileExists(path);
        }
    }

    // Mutates a source exactly once while the inventory is reading it, so the post-build
    // fingerprint check must detect an inconsistent snapshot and retry.
    private sealed class MutateWhileReadingSourceFileSystem(
        FakeArchitectureFileSystem inner, string target, string replacement, DateTime replacementVersion)
        : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private bool _changed;

        public override string ReadAllText(string path)
        {
            if (!_changed
                && string.Equals(
                    NormalizeTestPath(path), NormalizeTestPath(target), StringComparison.OrdinalIgnoreCase))
            {
                _changed = true;
                inner.AddFile(path, replacement, replacementVersion);
            }

            return base.ReadAllText(path);
        }
    }

    private sealed class AlternatingEnumerationFileSystem(IArchitectureFileSystem inner) : DelegatingFileSystem
    {
        protected override IArchitectureFileSystem Inner => inner;

        private int _enumerations;

        public override IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        {
            string[] files = base.EnumerateFiles(path, searchPattern, searchOption).ToArray();
            if (Interlocked.Increment(ref _enumerations) % 2 == 0)
            {
                Array.Reverse(files);
            }

            return files;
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
