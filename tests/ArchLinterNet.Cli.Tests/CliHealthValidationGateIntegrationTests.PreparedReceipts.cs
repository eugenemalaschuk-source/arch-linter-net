using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;

namespace ArchLinterNet.Cli.Tests;

internal sealed partial class CliHealthValidationGateIntegrationTests
{
    [Test]
    public void Health_ValidationGate_PreflightBlockedPreservesHealthJsonAndFailsValidation()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"health-prepared-receipt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string projectPath = Path.Combine(directory, "HealthFixture.csproj");
        string policyPath = Path.Combine(directory, "architecture.yml");
        string baselinePath = Path.Combine(directory, "baseline.yml");
        string nugetConfigPath = Path.Combine(directory, "NuGet.Config");

        try
        {
            File.WriteAllText(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>HealthFixture</AssemblyName>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(directory, "Class1.cs"), "namespace HealthFixture; public sealed class Marker { }");
            File.WriteAllText(nugetConfigPath, """
                <configuration>
                  <packageSources>
                    <clear />
                  </packageSources>
                </configuration>
                """);
            File.WriteAllText(policyPath, """
                version: 1
                name: Health prepared receipt preflight fixture
                layers:
                  fixture:
                    namespace: HealthFixture
                analysis:
                  projects:
                    - HealthFixture.csproj
                  target_assemblies:
                    - HealthFixture
                  unmatched_ignored_violations: error
                contracts:
                  strict: []
                  audit: []
                """);
            File.WriteAllText(baselinePath, "version: 3\nbaseline: {}\nmetric_baselines: []\n");

            (int restoreExit, string restoreOutput, string restoreError) = RunDotnet(
                directory, "restore", projectPath, "--configfile", nugetConfigPath, "--nologo");
            Assert.That(restoreExit, Is.EqualTo(0), $"{restoreOutput}{Environment.NewLine}{restoreError}");
            (int buildExit, string buildOutput, string buildError) = RunDotnet(
                directory, "build", projectPath, "--no-restore", "--nologo");
            Assert.That(buildExit, Is.EqualTo(0), $"{buildOutput}{Environment.NewLine}{buildError}");

            (int defaultExit, string defaultJson, string defaultError) = RunHealth(
                policyPath, baselinePath, validationGate: null, usePreparedReceipts: true);
            (int gatedExit, string gatedJson, string gatedError) = RunHealth(
                policyPath, baselinePath, usePreparedReceipts: true);
            using var defaultHealth = JsonDocument.Parse(defaultJson);
            using var gatedHealth = JsonDocument.Parse(gatedJson);
            JsonElement defaultEvidence = defaultHealth.RootElement.GetProperty("report_evidence");
            JsonElement gatedEvidence = gatedHealth.RootElement.GetProperty("report_evidence");
            JsonElement gatedOutcomes = gatedEvidence.GetProperty("validation_outcomes");
            bool hasPreflightFinding = gatedOutcomes.EnumerateArray().Any(receipt =>
                receipt.GetProperty("findings").EnumerateArray().Any(finding =>
                    finding.GetProperty("kind").GetString() == "build_state_preflight"));
            string defaultSchemaId = defaultHealth.RootElement.GetProperty("schema_id").GetString()!;
            string gatedSchemaId = gatedHealth.RootElement.GetProperty("schema_id").GetString()!;
            string defaultHealthState = defaultHealth.RootElement.GetProperty("health").GetString()!;
            string gatedHealthState = gatedHealth.RootElement.GetProperty("health").GetString()!;
            string defaultGate = defaultHealth.RootElement.GetProperty("gate").GetString()!;
            string gatedGate = gatedHealth.RootElement.GetProperty("gate").GetString()!;
            string defaultDimensions = defaultHealth.RootElement.GetProperty("dimensions").GetRawText();
            string gatedDimensions = gatedHealth.RootElement.GetProperty("dimensions").GetRawText();
            string defaultOutcomes = defaultEvidence.GetProperty("validation_outcomes").GetRawText();
            string gatedValidationOutcomes = gatedEvidence.GetProperty("validation_outcomes").GetRawText();

            Assert.Multiple(() =>
            {
                Assert.That(defaultExit, Is.EqualTo(2), $"stderr: {defaultError}");
                Assert.That(gatedExit, Is.EqualTo(1), $"stderr: {gatedError}");
                Assert.That(defaultSchemaId, Is.EqualTo("architecture-health/v1"));
                Assert.That(gatedSchemaId, Is.EqualTo("architecture-health/v1"));
                Assert.That(defaultHealthState, Is.EqualTo("unassessable"));
                Assert.That(gatedHealthState, Is.EqualTo(defaultHealthState));
                Assert.That(gatedGate, Is.EqualTo(defaultGate));
                Assert.That(gatedDimensions, Is.EqualTo(defaultDimensions));
                Assert.That(gatedValidationOutcomes, Is.EqualTo(defaultOutcomes));
                Assert.That(hasPreflightFinding, Is.True, "The Health receipt must preserve blocked preflight findings.");
                Assert.That(gatedJson, Does.Contain("No ArchLinterNet build receipt was found"));
            });
        }
        finally
        {
            DeleteDirectoryIfPresent(directory);
        }
    }

    [Test]
    public void Health_ValidationGate_InvalidUnmatchedSeverityMatchesValidate()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"health-invalid-severity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string policyPath = Path.Combine(directory, "architecture.yml");
        string baselinePath = Path.Combine(directory, "baseline.yml");
        File.WriteAllText(policyPath, """
            version: 1
            name: Health invalid unmatched severity fixture
            layers:
              core:
                namespace: ArchLinterNet.Core
            analysis:
              target_assemblies:
                - ArchLinterNet.Core
              unmatched_ignored_violations: erorr
            contracts:
              strict: []
              audit: []
            """);
        File.WriteAllText(baselinePath, "version: 3\nbaseline: {}\nmetric_baselines: []\n");

        try
        {
            (int healthExit, string healthJson, string healthError) = RunHealth(policyPath, baselinePath);
            (int validateExit, string validateJson, string validateError) = RunValidate(policyPath, baselinePath);
            using var health = JsonDocument.Parse(healthJson);
            using var validate = JsonDocument.Parse(validateJson);
            string healthKind = health.RootElement.GetProperty("kind").GetString()!;
            string healthMessage = health.RootElement.GetProperty("error").GetProperty("message").GetString()!;
            string validateMessage = validate.RootElement.GetProperty("message").GetString()!;

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(2), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(2), $"stderr: {validateError}");
                Assert.That(healthKind, Is.EqualTo("command_error"));
                Assert.That(healthMessage, Does.Contain("analysis.unmatched_ignored_violations"));
                Assert.That(validateMessage, Does.Contain("analysis.unmatched_ignored_violations"));
                Assert.That(healthJson, Does.Contain("erorr"));
                Assert.That(validateJson, Does.Contain("erorr"));
            });
        }
        finally
        {
            DeleteIfPresent(policyPath);
            DeleteIfPresent(baselinePath);
            DeleteDirectoryIfPresent(directory);
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunDotnet(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process();
        process.StartInfo = startInfo;
        process.Start();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdoutTask, stderrTask);
        return (process.ExitCode, stdoutTask.Result, stderrTask.Result);
    }

    private static void DeleteDirectoryIfPresent(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
