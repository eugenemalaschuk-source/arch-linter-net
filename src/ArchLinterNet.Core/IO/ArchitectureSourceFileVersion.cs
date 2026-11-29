using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

// The single file-version definition shared by the source-text cache and the discovery inventory.
// Last-write time is the repository's existing change signal; length is included for real files so
// a same-timestamp rewrite that changes size cannot masquerade as unchanged. A same-timestamp and
// same-size rewrite is out of scope for the documented immutable-run contract.
internal readonly record struct ArchitectureSourceFileVersion(DateTime WriteTimeUtc, long Length)
{
    internal static ArchitectureSourceFileVersion Read(IArchitectureFileSystem fileSystem, string path)
    {
        DateTime writeTimeUtc = fileSystem.GetLastWriteTimeUtc(path);
        long length = File.Exists(path) ? new FileInfo(path).Length : -1;
        return new ArchitectureSourceFileVersion(writeTimeUtc, length);
    }
}
