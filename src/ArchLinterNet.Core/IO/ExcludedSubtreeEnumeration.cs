using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

// Issue #1133: Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories) walks every
// entry under a root before a caller's exclusion filter can reject it. This helper walks the same
// tree but declines to enter a directory as soon as the caller's own rule excludes its whole
// subtree. Exclusion knowledge stays with each caller: the helper only asks the supplied predicate
// and never broadens, merges or replaces any caller's policy.
//
// The platform recursive enumerator is breadth-first: files in a directory, then files in each
// child directory in enumeration order, then grandchildren. This helper preserves that order,
// which matters when a caller stops early on an input budget. Hidden/system entries and reparse
// points remain governed by the options supplied by each caller.
//
// Contract exception (accepted for #1133): a directory rejected by the caller's rule is never
// opened, so an access failure inside an excluded subtree no longer surfaces. Directories that
// are still in scope keep the original error behavior: the root is opened exactly as the platform
// recursive enumerator opens it (a missing root throws DirectoryNotFoundException), a vanished
// child directory discovered during the walk is skipped as the platform enumerator does, and
// other access errors (for example UnauthorizedAccessException) propagate.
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
        Queue<string> pending = new();
        pending.Enqueue(root);
        bool isRoot = true;

        while (pending.Count > 0)
        {
            string directory = pending.Dequeue();
            onDirectoryVisited?.Invoke(directory);

            // The root is opened exactly as Directory.EnumerateFiles(root, ..., AllDirectories)
            // opens it: a root that disappeared before opening throws DirectoryNotFoundException
            // and is never converted into an empty or partial result. Only child directories that
            // were discovered by this walk get the platform's tolerance for a directory that
            // disappears between discovery and opening.
            bool tolerateMissingChild = !isRoot;
            isRoot = false;

            foreach (string file in Enumerate(enumerateFiles, directory, tolerateMissingChild))
            {
                onFileVisited?.Invoke(file);
                yield return file;
            }

            foreach (string child in Enumerate(enumerateDirectories, directory, tolerateMissingChild))
            {
                // The caller's rule is evaluated exactly once, at the directory entry boundary.
                // A rejected directory is neither enumerated nor queued, so a deep excluded
                // subtree costs one predicate call instead of one visit per contained file.
                if (!isSubtreeExcluded(child))
                {
                    pending.Enqueue(child);
                }
            }
        }
    }

    private static IEnumerable<string> Enumerate(
        Func<string, IEnumerable<string>> enumerate,
        string directory,
        bool tolerateMissingChild)
    {
        return tolerateMissingChild
            ? IgnoreDirectoryGone(enumerate, directory)
            : enumerate(directory);
    }

    // The platform recursive enumerator ignores a child directory that disappears between being
    // discovered and being opened. Opening each directory as its own root would otherwise throw
    // DirectoryNotFoundException. Only that condition is suppressed for child directories; the
    // root keeps its original throw, and other access errors keep their original behavior.
    private static IEnumerable<string> IgnoreDirectoryGone(
        Func<string, IEnumerable<string>> enumerate,
        string directory)
    {
        IEnumerator<string> enumerator;
        try
        {
            enumerator = enumerate(directory).GetEnumerator();
        }
        catch (DirectoryNotFoundException)
        {
            yield break;
        }

        using (enumerator)
        {
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        yield break;
                    }

                    current = enumerator.Current;
                }
                catch (DirectoryNotFoundException)
                {
                    yield break;
                }

                yield return current;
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
