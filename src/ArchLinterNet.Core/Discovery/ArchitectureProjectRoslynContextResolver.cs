using ArchLinterNet.Core.Discovery.Abstractions;
using Buildalyzer;
using Buildalyzer.Environment;
using Buildalyzer.IO;

namespace ArchLinterNet.Core.Discovery;

internal sealed class ArchitectureProjectRoslynContextResolver : IArchitectureProjectRoslynContextResolver
{
    // Legacy convenience overload for callers that do not have an analysis context. The authoritative
    // path below always receives the policy's configuration and target framework.
    public ArchitectureProjectRoslynResolution Resolve(
        string projectAbsolutePath, CancellationToken cancellationToken = default) =>
        Resolve(projectAbsolutePath, "Debug", null, cancellationToken);

    public ArchitectureProjectRoslynResolution Resolve(
        string projectAbsolutePath,
        string configuration,
        string? targetFramework,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(projectAbsolutePath))
        {
            return ArchitectureProjectRoslynResolution.Failure(
                $"Project file '{projectAbsolutePath}' does not exist.");
        }

        if (string.IsNullOrWhiteSpace(configuration))
        {
            return ArchitectureProjectRoslynResolution.Failure(
                $"Build configuration for project '{projectAbsolutePath}' is not specified.");
        }

        try
        {
            using ArchitectureDesignTimeBuildIsolation isolation = ArchitectureDesignTimeBuildIsolation.Create(projectAbsolutePath);
            AnalyzerManager manager = new();
            IProjectAnalyzer? analyzer = manager.GetProject(IOPath.Parse(projectAbsolutePath));

            if (analyzer == null)
            {
                return ArchitectureProjectRoslynResolution.Failure(
                    $"Buildalyzer could not create a project analyzer for '{projectAbsolutePath}'.");
            }

            // Match analysis.configuration and analysis.target_framework so conditional Compile items
            // are evaluated for the build context the policy actually analyses, not MSBuild's defaults.
            analyzer.SetGlobalProperty("Configuration", configuration);
            if (!string.IsNullOrWhiteSpace(targetFramework))
            {
                analyzer.SetGlobalProperty("TargetFramework", targetFramework);
            }

            analyzer.SetGlobalProperty("CleanFile", isolation.CleanFileName);
            IAnalyzerResults results = analyzer.Build(new EnvironmentOptions { DesignTime = true, Restore = false });
            cancellationToken.ThrowIfCancellationRequested();

            List<IAnalyzerResult> candidates = results.Results
                .Where(candidate => candidate.Succeeded)
                .Where(candidate => string.IsNullOrWhiteSpace(targetFramework)
                    || string.Equals(candidate.TargetFramework, targetFramework, StringComparison.OrdinalIgnoreCase))
                .ToList();

            List<IAnalyzerResult> perTargetFramework = candidates
                .Where(candidate => !string.IsNullOrWhiteSpace(candidate.TargetFramework))
                .ToList();
            if (perTargetFramework.Count > 0) candidates = perTargetFramework;

            if (candidates.Count == 0)
            {
                return ArchitectureProjectRoslynResolution.Failure(
                    $"MSBuild design-time build did not succeed for project '{projectAbsolutePath}' " +
                    $"with configuration '{configuration}'"
                    + (string.IsNullOrWhiteSpace(targetFramework) ? "." : $" and target framework '{targetFramework}'."));
            }

            if (candidates.Count > 1)
            {
                return ArchitectureProjectRoslynResolution.Failure(
                    $"MSBuild design-time build produced {candidates.Count} results for project '{projectAbsolutePath}'; " +
                    "analysis.target_framework is required to select a single compile inventory.");
            }

            IAnalyzerResult result = candidates[0];
            List<string> sourceFiles = new();
            foreach (string sourceFile in result.SourceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sourceFiles.Add(sourceFile);
            }

            List<string> references = new();
            foreach (string reference in result.References)
            {
                cancellationToken.ThrowIfCancellationRequested();
                references.Add(reference);
            }

            return ArchitectureProjectRoslynResolution.Success(new ArchitectureProjectRoslynContext(
                projectAbsolutePath, sourceFiles, references));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ArchitectureProjectRoslynResolution.Failure(
                $"MSBuild evaluation threw for project '{projectAbsolutePath}': {ex.Message}");
        }
    }
}
