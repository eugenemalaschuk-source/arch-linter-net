using System.IO.Enumeration;
using ArchLinterNet.Core.IO.Abstractions;

namespace ArchLinterNet.Core.IO;

// Issue #1133: Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories) walks every
// entry under a root before a caller's exclusion filter can reject it. For the physical file
// system this helper uses the platform's own recursive enumerator with ShouldRecursePredicate, so
// a directory rejected by the caller's rule is never opened while every other platform behavior
// (breadth-first order, root errors, vanished children, hidden/reparse options) stays intact.
// The IArchitectureFileSystem overload keeps an explicit walk with the same order and error
// boundary, and is also used by the internal observation callbacks for deterministic evidence.
//
// Exclusion knowledge stays with each caller: the helper only asks the supplied predicate and
// never broadens, merges or replaces any caller's policy.
//
// Contract exception (accepted for #1133): a directory rejected by the caller's rule is never
// opened, so an access failure inside an excluded subtree no longer surfaces. Directories that
// are still in scope keep the original error behavior: the root is opened exactly as the platform
// recursive enumerator opens it (a missing root throws DirectoryNotFoundException), a vanished
// child directory discovered during the walk is skipped only when it is being opened, and errors
// raised while reading an already-open directory propagate. Other access errors also propagate
// unless the caller's own EnumerationOptions.IgnoreInaccessible says otherwise.
internal static class ExcludedSubtreeEnumeration
{
    // EnumerationOptions equivalent of Directory.EnumerateFiles(..., SearchOption.AllDirectories):
    // hidden/system entries are included and inaccessible directories propagate, rather than being
    // silently skipped as EnumerationOptions' default IgnoreInaccessible would do.
    // Mirrors EnumerationOptions.CompatibleRecursive, which is what Directory.EnumerateFiles(...,
    // SearchOption.AllDirectories) uses: Win32 pattern matching, all attributes included and
    // inaccessible directories propagated.
    private static readonly EnumerationOptions _searchOptionAllDirectoriesOptions = new()
    {
        RecurseSubdirectories = true,
        MatchType = MatchType.Win32,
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
    // RecurseSubdirectories enabled and subtree pruning at the recursion boundary.
    internal static IEnumerable<string> EnumerateFiles(
        string root,
        string searchPattern,
        Func<string, bool> isSubtreeExcluded,
        EnumerationOptions options,
        Action<string>? onDirectoryVisited = null,
        Action<string>? onFileVisited = null)
    {
        // Observation callbacks are an evidence-only seam. Directory visits cannot be reported
        // faithfully by the native enumerator, so instrumented runs use the explicit walk; the
        // accepted input set is identical (asserted by the canonical-output regressions). Timing
        // in the benchmark always calls the public API and never takes this path.
        if (onDirectoryVisited is not null || onFileVisited is not null)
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

        string expression = options.MatchType == MatchType.Win32
            ? FileSystemName.TranslateWin32Expression(searchPattern)
            : searchPattern;
        // Method groups keep the ref-struct parameter typed without an explicit lambda parameter
        // declaration, which the platform delegate requires and style inspections reject there.
        return new FileSystemEnumerable<string>(root, FullPath, options)
        {
            ShouldIncludePredicate = Include,
            ShouldRecursePredicate = Recurse
        };

        static string FullPath(ref FileSystemEntry entry)
        {
            return entry.ToFullPath();
        }

        bool Include(ref FileSystemEntry entry)
        {
            return !entry.IsDirectory && MatchesPattern(expression, entry.FileName, options);
        }

        bool Recurse(ref FileSystemEntry entry)
        {
            return !isSubtreeExcluded(entry.ToFullPath());
        }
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
        // ArchitectureFileSystem.Real is the production implementation used by discovery. It
        // delegates to Directory.EnumerateFiles/Directory.EnumerateDirectories, so route it through
        // the native recursive enumerator too and avoid the two-scan walk on allowed directories.
        // Custom in-memory file systems (and instrumented runs) keep the explicit walk.
        if (fileSystem is ArchitectureFileSystem && onDirectoryVisited is null && onFileVisited is null)
        {
            return EnumerateFiles(root, searchPattern, isSubtreeExcluded, _searchOptionAllDirectoriesOptions);
        }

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
            // disappears while being opened.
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

    // A child directory can disappear between being discovered and being opened. Only that
    // opening stage is tolerated. Once the enumerator has yielded an entry, a subsequent
    // DirectoryNotFoundException is a read error and must propagate, matching the platform
    // enumerator and keeping build-state fail-closed.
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
            // A custom IArchitectureFileSystem may open lazily on the first MoveNext instead of
            // in GetEnumerator. Tolerate that first step only; never swallow a later read error.
            bool opening = true;
            while (true)
            {
                bool moved;
                try
                {
                    moved = enumerator.MoveNext();
                }
                catch (DirectoryNotFoundException) when (opening)
                {
                    yield break;
                }

                opening = false;
                if (!moved)
                {
                    yield break;
                }

                yield return enumerator.Current;
            }
        }
    }

    // Mirrors FileSystemEnumerableFactory.MatchesPattern used by Directory.EnumerateFiles. The
    // internal callers pass simple file-name patterns ("*", "*.cs"), so no path normalization is
    // needed here.
    private static bool MatchesPattern(string expression, ReadOnlySpan<char> name, EnumerationOptions options)
    {
        // PathInternal.IsCaseSensitive is false on Windows, macOS, iOS and tvOS. Mirror that
        // exactly: on a case-insensitive platform "*.cs" must also match ".CS" and ".Cs", or the
        // manifest would silently drop valid inputs and still report VerifiedCacheEligible.
        bool isCaseSensitive = !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                                 || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS());
        bool ignoreCase = options.MatchCasing == MatchCasing.CaseInsensitive
            || (options.MatchCasing == MatchCasing.PlatformDefault && !isCaseSensitive);
        return options.MatchType == MatchType.Win32
            ? FileSystemName.MatchesWin32Expression(expression, name, ignoreCase)
            : FileSystemName.MatchesSimpleExpression(expression, name, ignoreCase);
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
