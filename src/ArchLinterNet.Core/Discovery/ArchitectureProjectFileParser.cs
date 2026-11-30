using System.Xml.Linq;
using ArchLinterNet.Core.IO;
using ArchLinterNet.Core.IO.Abstractions;
using ArchLinterNet.Core.Profiling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ArchLinterNet.Core.Discovery;

internal sealed class ArchitectureProjectFileParser : IArchitectureProjectFileParser
{
    private const string IncludeAttribute = "Include";
    private static readonly char[] _pathSeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    public DiscoveredProjectFile Parse(string projectPath, IArchitectureFileSystem? fileSystem = null)
    {
        return Parse(projectPath, fileSystem, null);
    }

    internal static DiscoveredProjectFile Parse(
        string projectPath,
        IArchitectureFileSystem? fileSystem,
        BenchmarkWorkObserver? benchmarkWorkObserver,
        ArchitectureProjectSourceSnapshot? projectSources = null)
    {
        fileSystem ??= ArchitectureFileSystem.Real;
        benchmarkWorkObserver?.RecordProjectFileParse();
        var document = XDocument.Parse(fileSystem.ReadAllText(projectPath));

        XElement[] propertyGroups = document.Descendants("PropertyGroup").ToArray();

        string resolvedAssemblyName = ResolveAssemblyName(propertyGroups, projectPath);
        List<string> frameworks = ResolveTargetFrameworks(propertyGroups);

        List<ArchitectureDiscoveredPackageReference> packageReferences =
            ParsePackageReferences(document, projectPath, fileSystem);
        List<ArchitectureDiscoveredFrameworkReference> frameworkReferences =
            ParseFrameworkReferences(document, projectPath);
        Dictionary<string, ArchitectureDiscoveredProjectProperty> properties =
            ParseProperties(document, projectPath, fileSystem);
        List<ArchitectureDiscoveredFriendAssembly> friendAssemblies =
            ParseFriendAssemblies(document, projectPath, fileSystem, projectSources);
        List<ArchitectureDiscoveredProjectReference> projectReferences = ParseProjectReferences(document, projectPath);

        return new DiscoveredProjectFile(
            Path.GetFullPath(projectPath),
            resolvedAssemblyName,
            frameworks,
            packageReferences,
            frameworkReferences,
            properties,
            friendAssemblies,
            projectReferences);
    }

    private static string ResolveAssemblyName(XElement[] propertyGroups, string projectPath)
    {
        string? assemblyName = propertyGroups
            .Select(group => group.Element("AssemblyName")?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        return string.IsNullOrWhiteSpace(assemblyName)
            ? Path.GetFileNameWithoutExtension(projectPath)
            : assemblyName.Trim();
    }

    private static List<string> ResolveTargetFrameworks(XElement[] propertyGroups)
    {
        string? targetFrameworks = propertyGroups
            .Select(group => group.Element("TargetFrameworks")?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        if (!string.IsNullOrWhiteSpace(targetFrameworks))
            return targetFrameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

        string? targetFramework = propertyGroups
            .Select(group => group.Element("TargetFramework")?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        return !string.IsNullOrWhiteSpace(targetFramework)
            ? [targetFramework.Trim()]
            : [];
    }

    private static Dictionary<string, ArchitectureDiscoveredProjectProperty> ParseProperties(
        XDocument document, string projectPath, IArchitectureFileSystem fileSystem)
    {
        Dictionary<string, ArchitectureDiscoveredProjectProperty> properties =
            new(StringComparer.OrdinalIgnoreCase);

        foreach (string propsPath in EnumerateDirectoryBuildProps(projectPath, fileSystem))
        {
            var propsDocument = XDocument.Parse(fileSystem.ReadAllText(propsPath));
            MergeScalarProperties(propsDocument, propsPath, properties);
        }

        MergeScalarProperties(document, Path.GetFullPath(projectPath), properties);
        return properties;
    }

    private static List<ArchitectureDiscoveredPackageReference> ParsePackageReferences(
        XDocument document, string projectPath, IArchitectureFileSystem fileSystem)
    {
        var rawReferences = document.Descendants("PackageReference")
            .Select(element =>
            {
                string? id = element.Attribute(IncludeAttribute)?.Value;
                string? version = element.Attribute("Version")?.Value ?? element.Element("Version")?.Value;
                return (Id: id, Version: string.IsNullOrWhiteSpace(version) ? null : version.Trim());
            })
            .Where(reference => !string.IsNullOrWhiteSpace(reference.Id))
            .Select(reference => (PackageId: reference.Id!.Trim(), reference.Version))
            .ToList();

        if (rawReferences.Count == 0) return new List<ArchitectureDiscoveredPackageReference>();

        Dictionary<string, string>? centralPackageVersions = null;

        return rawReferences
            .Select(reference =>
            {
                if (reference.Version != null)
                    return new ArchitectureDiscoveredPackageReference(reference.PackageId, reference.Version);

                centralPackageVersions ??= LoadCentralPackageVersions(projectPath, fileSystem);
                string? resolvedVersion = centralPackageVersions.GetValueOrDefault(reference.PackageId);

                return new ArchitectureDiscoveredPackageReference(reference.PackageId, resolvedVersion);
            })
            .ToList();
    }

    private static List<ArchitectureDiscoveredFrameworkReference> ParseFrameworkReferences(XDocument document,
        string projectPath)
    {
        string sourcePath = Path.GetFullPath(projectPath);

        return document.Descendants("FrameworkReference")
            .Select(element =>
            {
                string? include = element.Attribute(IncludeAttribute)?.Value;
                string? condition = element.Attribute("Condition")?.Value;
                return (Include: include, Condition: string.IsNullOrWhiteSpace(condition) ? null : condition.Trim());
            })
            .Where(reference => !string.IsNullOrWhiteSpace(reference.Include))
            .Select(reference => new ArchitectureDiscoveredFrameworkReference(
                reference.Include!.Trim(), string.Empty, true, sourcePath, reference.Condition))
            .ToList();
    }

    private static List<ArchitectureDiscoveredFriendAssembly> ParseFriendAssemblies(
        XDocument document,
        string projectPath,
        IArchitectureFileSystem fileSystem,
        ArchitectureProjectSourceSnapshot? projectSources)
    {
        string sourcePath = Path.GetFullPath(projectPath);
        IEnumerable<ArchitectureDiscoveredFriendAssembly> projectFileDeclarations = document
            .Descendants("InternalsVisibleTo")
            .Select(element => element.Attribute(IncludeAttribute)?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => new ArchitectureDiscoveredFriendAssembly(value!.Trim(), sourcePath));

        string projectDirectory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
        IEnumerable<ArchitectureDiscoveredFriendAssembly> sourceDeclarations =
            projectSources?.FriendAssemblies
            ?? ParseSourceFriendAssemblies(projectDirectory, fileSystem);

        return projectFileDeclarations
            .Concat(sourceDeclarations)
            .GroupBy(entry => entry.AssemblyName, StringComparer.Ordinal)
            .Select(group => group.OrderBy(entry => entry.SourcePath, StringComparer.OrdinalIgnoreCase).First())
            .OrderBy(entry => entry.AssemblyName, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<ArchitectureDiscoveredFriendAssembly> ParseSourceFriendAssemblies(
        string projectDirectory, IArchitectureFileSystem fileSystem)
    {
        if (!fileSystem.DirectoryExists(projectDirectory)) yield break;

        // Discovery's any-segment bin/obj rule excludes a whole subtree at the first matching
        // directory. Ordering is re-established below, so pruning cannot change parser results.
        foreach (string file in ExcludedSubtreeEnumeration.EnumerateFiles(
                     projectDirectory, "*.cs",
                     directory => IsUnderBuildOutputDirectory(projectDirectory, directory),
                     fileSystem)
                     .Where(file => !IsUnderBuildOutputDirectory(projectDirectory, file))
                     .OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
        {
            string sourceText = fileSystem.ReadAllText(file);
            foreach (ArchitectureDiscoveredFriendAssembly friendAssembly in
                ParseSourceFriendAssembliesFromText(file, sourceText))
            {
                yield return friendAssembly;
            }
        }
    }

    // Shared by the direct path and the per-discovery source inventory. Parsing uses default
    // options on purpose: friend-assembly discovery is metadata-only and must not inherit a
    // condition set's preprocessor symbols.
    internal static IEnumerable<ArchitectureDiscoveredFriendAssembly> ParseSourceFriendAssembliesFromText(
        string filePath, string sourceText)
    {
        string fullPath = Path.GetFullPath(filePath);
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(sourceText);
        CompilationUnitSyntax root = syntaxTree.GetCompilationUnitRoot();

        foreach (string assemblyName in CollectFriendAssembliesFromAttributes(root.AttributeLists).OfType<string>())
            yield return new ArchitectureDiscoveredFriendAssembly(assemblyName, fullPath);

        foreach (MemberDeclarationSyntax member in root.Members)
            foreach (string assemblyName in CollectFriendAssembliesFromAttributes(member.AttributeLists)
                         .OfType<string>())
                yield return new ArchitectureDiscoveredFriendAssembly(assemblyName, fullPath);
    }

    private static IEnumerable<string?> CollectFriendAssembliesFromAttributes(
        SyntaxList<AttributeListSyntax> attributeLists)
    {
        foreach (AttributeListSyntax attributeList in attributeLists)
        {
            if (attributeList.Target?.Identifier.IsKind(SyntaxKind.AssemblyKeyword) != true) continue;

            foreach (AttributeSyntax attribute in attributeList.Attributes)
                yield return ExtractInternalsVisibleToAssemblyName(attribute);
        }
    }

    private static string? ExtractInternalsVisibleToAssemblyName(AttributeSyntax attribute)
    {
        string nameText = attribute.Name.ToString();
        if (!nameText.EndsWith("InternalsVisibleTo", StringComparison.Ordinal)
            && !nameText.EndsWith("InternalsVisibleToAttribute", StringComparison.Ordinal))
            return null;

        SeparatedSyntaxList<AttributeArgumentSyntax>? arguments = attribute.ArgumentList?.Arguments;
        if (arguments == null || arguments.Value.Count != 1) return null;

        ExpressionSyntax expression = arguments.Value[0].Expression;
        if (expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText.Trim();

        return null;
    }

    private static List<ArchitectureDiscoveredProjectReference> ParseProjectReferences(XDocument document,
        string projectPath)
    {
        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? string.Empty;
        string sourcePath = Path.GetFullPath(projectPath);

        return document.Descendants("ProjectReference")
            .Select(element => element.Attribute(IncludeAttribute)?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeProjectReferencePath(projectDirectory, value!.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(value => new ArchitectureDiscoveredProjectReference(value, sourcePath))
            .ToList();
    }

    private static string NormalizeProjectReferencePath(string projectDirectory, string include)
    {
        char separator = Path.DirectorySeparatorChar;
        string normalized = include
            .Replace('\\', separator)
            .Replace('/', separator);
        return Path.GetFullPath(Path.Combine(projectDirectory, normalized));
    }

    private static IEnumerable<string> EnumerateDirectoryBuildProps(string projectPath,
        IArchitectureFileSystem fileSystem)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(projectPath));

        while (!string.IsNullOrEmpty(directory))
        {
            string candidate = Path.Combine(directory, "Directory.Build.props");
            if (fileSystem.FileExists(candidate))
            {
                yield return candidate;
                yield break;
            }

            string? parent = Path.GetDirectoryName(directory);
            if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)) break;

            directory = parent;
        }
    }

    internal static bool IsUnderBuildOutputDirectory(string projectDirectory, string filePath)
    {
        string relativePath = Path.GetRelativePath(projectDirectory, filePath);
        string[] segments = relativePath.Split(_pathSeparators);

        return segments.Any(segment =>
            string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static void MergeScalarProperties(
        XDocument document,
        string sourcePath,
        Dictionary<string, ArchitectureDiscoveredProjectProperty> properties)
    {
        foreach (XElement element in document.Descendants("PropertyGroup").Elements())
        {
            if (element.HasElements) continue;

            string name = element.Name.LocalName;
            string value = element.Value;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)) continue;

            properties[name] = new ArchitectureDiscoveredProjectProperty(name, value.Trim(), sourcePath);
        }
    }

    private static Dictionary<string, string> LoadCentralPackageVersions(
        string projectPath, IArchitectureFileSystem fileSystem)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(projectPath));

        while (!string.IsNullOrEmpty(directory))
        {
            string candidate = Path.Combine(directory, "Directory.Packages.props");
            if (fileSystem.FileExists(candidate))
            {
                var propsDocument = XDocument.Parse(fileSystem.ReadAllText(candidate));
                return propsDocument.Descendants("PackageVersion")
                    .Select(element => (Id: element.Attribute(IncludeAttribute)?.Value,
                        Version: element.Attribute("Version")?.Value))
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.Id) && !string.IsNullOrWhiteSpace(entry.Version))
                    .GroupBy(entry => entry.Id!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().Version!.Trim(),
                        StringComparer.OrdinalIgnoreCase);
            }

            string? parent = Path.GetDirectoryName(directory);
            if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)) break;

            directory = parent;
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
