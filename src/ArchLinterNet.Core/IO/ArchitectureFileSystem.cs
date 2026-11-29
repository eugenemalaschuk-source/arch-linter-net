using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

public sealed class ArchitectureFileSystem : IArchitectureFileSystem, IArchitectureEvidenceFileSystem
{
    public static readonly ArchitectureFileSystem Real = new();

    // Internal implementation detail: one metadata operation supplies both parts of the version
    // without adding a new interface to this public type's API surface.
    internal ArchitectureSourceFileVersion GetVersion(string path)
    {
        FileInfo info = new(path);
        return new ArchitectureSourceFileVersion(info.LastWriteTimeUtc, info.Exists ? info.Length : -1);
    }

    public Stream OpenRead(string path)
    {
        return File.OpenRead(path);
    }

    /// <inheritdoc />
    public Stream OpenRepositoryLocalRegularFile(string repositoryRoot, string repositoryRelativePath)
    {
        using RepositoryLocalRegularFileReader.RepositoryRoot root = RepositoryLocalRegularFileReader.OpenRepositoryRoot(repositoryRoot);
        return RepositoryLocalRegularFileReader.OpenRepositoryLocal(root, repositoryRelativePath);
    }

    public bool FileExists(string path)
    {
        return File.Exists(path);
    }

    public string ReadAllText(string path)
    {
        return File.ReadAllText(path);
    }

    public IEnumerable<string> ReadLines(string path)
    {
        return File.ReadLines(path);
    }

    public bool DirectoryExists(string path)
    {
        return Directory.Exists(path);
    }

    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateFiles(path, searchPattern, searchOption);
    }

    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateDirectories(path, searchPattern, searchOption);
    }

    public DateTime GetLastWriteTimeUtc(string path)
    {
        return File.GetLastWriteTimeUtc(path);
    }

    public string GetCurrentDirectory()
    {
        return Directory.GetCurrentDirectory();
    }
}
