using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

// Optional capability for file systems that can provide a single, authoritative metadata read.
// It is internal so the mandatory public IArchitectureFileSystem contract stays unchanged.
internal interface IArchitectureSourceFileVersionProvider
{
    ArchitectureSourceFileVersion GetVersion(string path);
}

// The single file-version definition shared by the source-text cache and the discovery inventory.
// Last-write time is the repository's existing change signal; length is included when the file
// system can report it, so a same-timestamp rewrite that changes size cannot masquerade as
// unchanged. A same-timestamp and same-size rewrite is out of scope for the immutable-run contract.
internal readonly record struct ArchitectureSourceFileVersion(DateTime WriteTimeUtc, long Length)
{
    internal static ArchitectureSourceFileVersion Read(IArchitectureFileSystem fileSystem, string path)
    {
        if (fileSystem is ArchitectureFileSystem realFileSystem)
        {
            return realFileSystem.GetVersion(path);
        }

        if (fileSystem is IArchitectureSourceFileVersionProvider provider)
        {
            return provider.GetVersion(path);
        }

        return new ArchitectureSourceFileVersion(fileSystem.GetLastWriteTimeUtc(path), Length: -1);
    }
}
