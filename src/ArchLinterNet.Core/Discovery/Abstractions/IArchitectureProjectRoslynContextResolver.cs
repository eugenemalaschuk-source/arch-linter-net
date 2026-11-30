namespace ArchLinterNet.Core.Discovery.Abstractions;

internal interface IArchitectureProjectRoslynContextResolver
{
    ArchitectureProjectRoslynResolution Resolve(
        string projectAbsolutePath,
        string configuration,
        string? targetFramework,
        CancellationToken cancellationToken = default);
}
