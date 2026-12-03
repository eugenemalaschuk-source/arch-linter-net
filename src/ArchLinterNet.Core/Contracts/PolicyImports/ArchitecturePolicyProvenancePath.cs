namespace ArchLinterNet.Core.Contracts.PolicyImports;

internal static class ArchitecturePolicyProvenancePath
{
    public const string Root = "";
    private const string ContractsPrefix = "/contracts/";

    public static string Property(string property) => AppendProperty(Root, property);

    public static string AppendProperty(string parent, string property)
    {
        return $"{Normalize(parent)}/{Escape(property)}";
    }

    public static string AppendIndex(string parent, int index)
    {
        return $"{Normalize(parent)}/{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    public static string Parent(string path)
    {
        string normalized = Normalize(path);
        int separator = normalized.LastIndexOf('/');
        return separator <= 0 ? Root : normalized[..separator];
    }

    public static bool IsSameOrDescendant(string path, string ancestor)
    {
        string normalizedPath = Normalize(path);
        string normalizedAncestor = Normalize(ancestor);
        return normalizedAncestor.Length == 0
            || normalizedPath == normalizedAncestor
            || normalizedPath.StartsWith(normalizedAncestor + "/", StringComparison.Ordinal);
    }

    public static bool IsDirectSequenceItem(string path, string sequencePath)
    {
        string normalizedPath = Normalize(path);
        string normalizedSequencePath = Normalize(sequencePath);
        string prefix = normalizedSequencePath + "/";
        return normalizedPath.StartsWith(prefix, StringComparison.Ordinal)
            && normalizedPath[prefix.Length..].IndexOf('/') < 0;
    }

    public static bool TryGetContractGroup(string path, out string group)
    {
        string normalized = Normalize(path);
        if (!normalized.StartsWith(ContractsPrefix, StringComparison.Ordinal))
        {
            group = string.Empty;
            return false;
        }

        string[] segments = normalized[ContractsPrefix.Length..].Split('/');
        if (segments.Length != 2 || !int.TryParse(segments[1], out _))
        {
            group = string.Empty;
            return false;
        }

        group = Unescape(segments[0]);
        return true;
    }

    internal static bool TryGetContractOwnerPrefix(string path, out ReadOnlySpan<char> prefix)
    {
        prefix = default;
        if (!path.StartsWith(ContractsPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        // JSON Pointer escapes slashes in property names, so raw slashes only separate segments.
        int groupLength = path.AsSpan(ContractsPrefix.Length).IndexOf('/');
        if (groupLength <= 0)
        {
            return false;
        }

        int indexStart = ContractsPrefix.Length + groupLength + 1;
        ReadOnlySpan<char> indexAndDescendants = path.AsSpan(indexStart);
        int indexLength = indexAndDescendants.IndexOf('/');
        ReadOnlySpan<char> index = indexLength < 0
            ? indexAndDescendants
            : indexAndDescendants[..indexLength];
        if (index.IsEmpty || (index.Length > 1 && index[0] == '0')
            || index.ContainsAnyExceptInRange('0', '9'))
        {
            return false;
        }

        prefix = path.AsSpan(0, indexStart + index.Length);
        return true;
    }

    public static string Normalize(string path)
    {
        return string.IsNullOrEmpty(path) || path == "/" ? Root : path;
    }

    private static string Escape(string value)
    {
        return value.Replace("~", "~0", StringComparison.Ordinal)
            .Replace("/", "~1", StringComparison.Ordinal);
    }

    private static string Unescape(string value)
    {
        return value.Replace("~1", "/", StringComparison.Ordinal)
            .Replace("~0", "~", StringComparison.Ordinal);
    }
}
