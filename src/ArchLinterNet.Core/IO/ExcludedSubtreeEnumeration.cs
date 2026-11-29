using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

// Issue #1133: Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories) walks every
// entry under a root before a caller's exclusion filter can reject it. This helper walks the same
// tree but declines to enter a directory as soon as the caller's own rule excludes its whole
// subtree. Exclusion knowledge stays with each caller: the helper only asks the supplied predicate
// and never broadens, merges or replaces any caller's policy.
//
// Traversal order matches the platform enumerator used by the original call sites: files in a
// directory are yielded first, then each child subtree in enumeration order. Hidden/system entries
// and reparse points are governed by the options supplied by the caller, exactly as before.
internal static class ExcludedSubtreeEnumeration
{
    // EnumerationOptions equivalent of Directory.EnumerateFiles(..., SearchOption.AllDirectories):
    // hidden/system entries are included and inaccessible directories propagate, rather than being
    // silently skipped as EnumerationOptions' default IgnoreInaccessible would do.
    private static readonly EnumerationOptions _searchOptionAllDirectoriesOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0,
        IgnoreInaccessible = false
    };

    // Equivalent to Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories), with
    // subtree pruning. Physical callers use this overload.
    internal static IEnumerable<string> EnumerateFiles(
        string root,
        string searchPattern,
        Func<string, bool> isSubtreeExcluded,
        Action<string>? onDirectoryVisited = null,
        Action<string>? onFileVisited = null)
    {
        return EnumerateFiles(
            root, searchPattern, isSubtreeExcluded, _searchOptionAllDirectoriesOptions,
            onDirectoryVisited, onFileVisited);
    }

    // Equivalent to Directory.EnumerateFiles(root, pattern, EnumerationOptions) with
    // RecurseSubdirectories enabled. A top-level copy of the options is used for each directory so
    // recursion stays under this helper's control while every other option is preserved.
    internal static IEnumerable<string> EnumerateFiles(
        string root,
        string searchPattern,
        Func<string, bool> isSubtreeExcluded,
        EnumerationOptions options,
        Action<string>? onDirectoryVisited = null,
        Action<string>? onFileVisited = null)
    {
        EnumerationOptions topLevelOptions = TopLevelCopy(options);
        return Walk(
            root,
            isSubtreeExcluded,
            directory => Directory.EnumerateFiles(directory, searchPattern, topLevelOptions),
            directory => Directory.EnumerateDirectories(directory, "*", topLevelOptions),
            onDirectoryVisited,
            onFileVisited);
    }

    // Enumeration through the discovery file-system seam. SearchOption.TopDirectoryOnly keeps the
    // same hidden/reparse behavior as the original SearchOption.AllDirectories calls for both real
    // and in-memory file systems; only the recursion moves into this helper.
    internal static IEnumerable<string> EnumerateFiles(
        string root,
        string searchPattern,
        Func<string, bool> isSubtreeExcluded,
        IArchitectureFileSystem fileSystem,
        Action<string>? onDirectoryVisited = null,
        Action<string>? onFileVisited = null)
    {
        return Walk(
            root,
            isSubtreeExcluded,
            directory => fileSystem.EnumerateFiles(directory, searchPattern, SearchOption.TopDirectoryOnly),
            directory => fileSystem.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly),
            onDirectoryVisited,
            onFileVisited);
    }

    private static IEnumerable<string> Walk(
        string root,
        Func<string, bool> isSubtreeExcluded,
        Func<string, IEnumerable<string>> enumerateFiles,
        Func<string, IEnumerable<string>> enumerateDirectories,
        Action<string>? onDirectoryVisited,
        Action<string>? onFileVisited)
    {
        Stack<string> pending = new();
        pending.Push(root);

        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            onDirectoryVisited?.Invoke(directory);

            foreach (string file in enumerateFiles(directory))
            {
                onFileVisited?.Invoke(file);
                yield return file;
            }

            List<string> children = new();
            foreach (string child in enumerateDirectories(directory))
            {
                // The caller's rule is evaluated exactly once, at the directory entry boundary.
                // A rejected directory is neither enumerated nor recursed into, so a deep excluded
                // subtree costs one predicate call instead of one visit per contained file.
                if (!isSubtreeExcluded(child))
                {
                    children.Add(child);
                }
            }

            for (int index = children.Count - 1; index >= 0; index--)
            {
                pending.Push(children[index]);
            }
        }
    }

    private static EnumerationOptions TopLevelCopy(EnumerationOptions options)
    {
        return new EnumerationOptions
        {
            AttributesToSkip = options.AttributesToSkip,
            IgnoreInaccessible = options.IgnoreInaccessible,
            MatchCasing = options.MatchCasing,
            MatchType = options.MatchType,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = options.ReturnSpecialDirectories
        };
    }
}
