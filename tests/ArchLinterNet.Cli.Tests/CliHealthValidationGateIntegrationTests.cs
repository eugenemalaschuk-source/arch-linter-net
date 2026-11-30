using System.Text.Json;
using NUnit.Framework;

namespace ArchLinterNet.Cli.Tests;

[TestFixture]
internal sealed partial class CliHealthValidationGateIntegrationTests : CliIntegrationTestBase
{
    private const string HealthExecutionContext = "health-strict-audit-integration";

    [Test]
    public void Health_ValidationGate_CleanSuccessMatchesValidateAndUsesOneSnapshot()
    {
        string baselinePath = CreateEmptyBaseline();
        string profilePath = Path.Combine(Path.GetTempPath(), $"health-validation-gate-{Guid.NewGuid():N}.json");
        try
        {
            (int healthExit, string healthJson, string healthError) = RunHealth(
                PassingPolicy, baselinePath, profilePath: profilePath);
            (int validateExit, _, string validateError) = RunValidate(PassingPolicy, baselinePath);
            using var health = JsonDocument.Parse(healthJson);
            using var profile = JsonDocument.Parse(File.ReadAllText(profilePath));
            JsonElement counters = profile.RootElement.GetProperty("Counters");
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");
            string schemaId = health.RootElement.GetProperty("schema_id").GetString()!;
            string gate = health.RootElement.GetProperty("gate").GetString()!;
            string firstMode = validationOutcomes[0].GetProperty("mode").GetString()!;
            string secondMode = validationOutcomes[1].GetProperty("mode").GetString()!;
            int policyCompositions = counters.GetProperty("PolicyCompositions").GetInt32();
            int projectGraphEvaluations = counters.GetProperty("ProjectGraphEvaluations").GetInt32();
            int modesEvaluated = counters.GetProperty("ModesEvaluated").GetInt32();
            int snapshotMaterializations = counters.GetProperty("SnapshotMaterializations").GetInt32();
            int validationOutcomeCount = validationOutcomes.GetArrayLength();

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(0), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(schemaId, Is.EqualTo("architecture-health/v1"));
                Assert.That(gate, Is.EqualTo("pass"));
                Assert.That(validationOutcomeCount, Is.EqualTo(2));
                Assert.That(firstMode, Is.EqualTo("audit"));
                Assert.That(secondMode, Is.EqualTo("strict"));
                Assert.That(policyCompositions, Is.EqualTo(1));
                Assert.That(projectGraphEvaluations, Is.EqualTo(1));
                Assert.That(modesEvaluated, Is.EqualTo(2));
                Assert.That(snapshotMaterializations, Is.EqualTo(1));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
            DeleteIfPresent(profilePath);
        }
    }

    [Test]
    public void Health_ValidationGate_AuditOnlyFailureBlocksAndKeepsHealthGateMeaning()
    {
        string baselinePath = CreateEmptyBaseline();
        string policyPath = Path.Combine(
            RepoRoot, "tests", "ArchLinterNet.Cli.Tests", "TestPolicies", "audit-failing-policy.yml");
        try
        {
            (int healthExit, string healthJson, string healthError) = RunHealth(policyPath, baselinePath);
            (int validateExit, string validateJson, string validateError) = RunValidate(policyPath, baselinePath);
            (int defaultHealthExit, string defaultHealthJson, string defaultHealthError) = RunHealth(
                policyPath, baselinePath, validationGate: null);
            using var health = JsonDocument.Parse(healthJson);
            using var validate = JsonDocument.Parse(validateJson);
            using var defaultHealth = JsonDocument.Parse(defaultHealthJson);
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");
            JsonElement auditOutcome = FindMode(validationOutcomes, "audit");
            JsonElement strictOutcome = FindMode(validationOutcomes, "strict");
            int validateResultCount = validate.RootElement.GetProperty("results").GetArrayLength();
            string defaultGate = defaultHealth.RootElement.GetProperty("gate").GetString()!;
            string defaultHealthState = defaultHealth.RootElement.GetProperty("health").GetString()!;
            string healthGate = health.RootElement.GetProperty("gate").GetString()!;
            string healthState = health.RootElement.GetProperty("health").GetString()!;
            int auditFindings = auditOutcome.GetProperty("findings").GetArrayLength();
            int strictFindings = strictOutcome.GetProperty("findings").GetArrayLength();

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(1), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(validateResultCount, Is.EqualTo(2));
                Assert.That(defaultHealthExit, Is.EqualTo(1), $"stderr: {defaultHealthError}");
                Assert.That(defaultGate, Is.EqualTo("fail"));
                Assert.That(defaultHealthState, Is.EqualTo("degrading"));
                Assert.That(healthGate, Is.EqualTo(defaultGate));
                Assert.That(healthState, Is.EqualTo(defaultHealthState));
                Assert.That(auditFindings, Is.GreaterThan(0));
                Assert.That(strictFindings, Is.EqualTo(0));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
        }
    }

    [Test]
    public void Health_ValidationGate_StrictOnlyFailureMatchesValidate()
    {
        string baselinePath = CreateEmptyBaseline();
        try
        {
            (int healthExit, string healthJson, string healthError) = RunHealth(GraphPolicy, baselinePath);
            (int validateExit, string validateJson, string validateError) = RunValidate(GraphPolicy, baselinePath);
            using var health = JsonDocument.Parse(healthJson);
            using var validate = JsonDocument.Parse(validateJson);
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");
            JsonElement strictOutcome = FindMode(validationOutcomes, "strict");
            JsonElement auditOutcome = FindMode(validationOutcomes, "audit");
            int validateResultCount = validate.RootElement.GetProperty("results").GetArrayLength();
            string healthGate = health.RootElement.GetProperty("gate").GetString()!;
            int strictFindings = strictOutcome.GetProperty("findings").GetArrayLength();
            int auditFindings = auditOutcome.GetProperty("findings").GetArrayLength();

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(1), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(validateResultCount, Is.EqualTo(2));
                Assert.That(healthGate, Is.EqualTo("fail"));
                Assert.That(strictFindings, Is.GreaterThan(0));
                Assert.That(auditFindings, Is.EqualTo(0));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
        }
    }

    [TestCase("strict")]
    [TestCase("audit")]
    public void Health_ValidationGate_StaleIgnoredViolationMatchesValidateAndPreservesHealth(
        string staleIgnoreMode)
    {
        string baselinePath = CreateEmptyBaseline();
        string policyPath = CreateStaleIgnoredViolationPolicy(staleIgnoreMode);
        string snapshotPath = Path.Combine(
            Path.GetTempPath(), $"health-validation-gate-{Guid.NewGuid():N}.json");
        try
        {
            (int defaultHealthExit, string defaultHealthJson, string defaultHealthError) = RunHealth(
                policyPath, baselinePath, validationGate: null);
            (int healthExit, string healthJson, string healthError) = RunHealth(policyPath, baselinePath);
            (int changeSnapshotHealthExit, string changeSnapshotHealthJson, string changeSnapshotHealthError) =
                RunHealth(policyPath, baselinePath, changeSnapshotPath: snapshotPath);
            (int validateExit, string validateJson, string validateError) = RunValidate(policyPath, baselinePath);

            using var defaultHealth = JsonDocument.Parse(defaultHealthJson);
            using var health = JsonDocument.Parse(healthJson);
            using var changeSnapshotHealth = JsonDocument.Parse(changeSnapshotHealthJson);
            using var validate = JsonDocument.Parse(validateJson);
            JsonElement defaultEvidence = defaultHealth.RootElement.GetProperty("report_evidence");
            JsonElement healthEvidence = health.RootElement.GetProperty("report_evidence");
            JsonElement changeSnapshotEvidence = changeSnapshotHealth.RootElement.GetProperty("report_evidence");
            JsonElement validationResult = validate.RootElement.GetProperty("results")
                .EnumerateArray()
                .Single(result => result.GetProperty("mode").GetString() == staleIgnoreMode);
            JsonElement validationFindings = healthEvidence.GetProperty("validation_outcomes");
            string defaultGate = defaultHealth.RootElement.GetProperty("gate").GetString()!;
            string healthGate = health.RootElement.GetProperty("gate").GetString()!;
            string defaultHealthState = defaultHealth.RootElement.GetProperty("health").GetString()!;
            string healthState = health.RootElement.GetProperty("health").GetString()!;
            string defaultDimensions = defaultHealth.RootElement.GetProperty("dimensions").GetRawText();
            string healthDimensions = health.RootElement.GetProperty("dimensions").GetRawText();
            string defaultValidationOutcomes = defaultEvidence.GetProperty("validation_outcomes").GetRawText();
            string healthValidationOutcomes = validationFindings.GetRawText();
            string changeSnapshotDimensions = changeSnapshotHealth.RootElement.GetProperty("dimensions").GetRawText();
            string defaultChangeSnapshotDimensions = defaultHealth.RootElement.GetProperty("dimensions").GetRawText();
            string changeSnapshotValidationOutcomes = changeSnapshotEvidence.GetProperty("validation_outcomes").GetRawText();
            string defaultChangeSnapshotValidationOutcomes = defaultEvidence.GetProperty("validation_outcomes").GetRawText();

            Assert.Multiple(() =>
            {
                Assert.That(validateExit, Is.EqualTo(1), $"stderr: {validateError}");
                Assert.That(validationResult.GetProperty("passed").GetBoolean(), Is.False);
                Assert.That(validationResult.GetProperty("violations").GetArrayLength(), Is.EqualTo(0));
                Assert.That(
                    validationResult.GetProperty("unmatched_ignored_violations").GetArrayLength(),
                    Is.GreaterThan(0));
                Assert.That(healthExit, Is.EqualTo(validateExit), $"stderr: {healthError}");
                Assert.That(changeSnapshotHealthExit, Is.EqualTo(validateExit),
                    $"stderr: {changeSnapshotHealthError}");
                Assert.That(File.Exists(snapshotPath), Is.True);
                Assert.That(defaultHealthExit, Is.Not.EqualTo(2), $"stderr: {defaultHealthError}");
                Assert.That(healthGate, Is.EqualTo(defaultGate));
                Assert.That(healthState, Is.EqualTo(defaultHealthState));
                Assert.That(healthDimensions, Is.EqualTo(defaultDimensions));
                Assert.That(healthValidationOutcomes, Is.EqualTo(defaultValidationOutcomes));
                Assert.That(changeSnapshotDimensions, Is.EqualTo(defaultChangeSnapshotDimensions));
                Assert.That(changeSnapshotValidationOutcomes, Is.EqualTo(defaultChangeSnapshotValidationOutcomes));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
            DeleteIfPresent(policyPath);
            DeleteIfPresent(snapshotPath);
        }
    }

    [Test]
    public void Health_ValidationGate_UnassessableEvidenceMatchesValidate()
    {
        string baselinePath = CreateEmptyBaseline();
        string policyPath = Path.Combine(
            RepoRoot, "tests", "ArchLinterNet.Cli.Tests", "TestPolicies", "metrics-unassessable-policy.yml");
        try
        {
            (int healthExit, string healthJson, string healthError) = RunHealth(policyPath, baselinePath);
            (int validateExit, string validateJson, string validateError) = RunValidate(policyPath, baselinePath);
            using var health = JsonDocument.Parse(healthJson);
            using var validate = JsonDocument.Parse(validateJson);
            string schemaId = health.RootElement.GetProperty("schema_id").GetString()!;
            string gate = health.RootElement.GetProperty("gate").GetString()!;
            int validateResultCount = validate.RootElement.GetProperty("results").GetArrayLength();

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(2), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(schemaId, Is.EqualTo("architecture-health/v1"));
                Assert.That(gate, Is.EqualTo("unassessable"));
                Assert.That(validateResultCount, Is.EqualTo(2));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
        }
    }

    [TestCase("strict", "strict,audit")]
    [TestCase("all", "strict")]
    public void Health_ValidationGate_RequiresSupportedValueAndAllMode(
        string mode,
        string validationGate)
    {
        (int exitCode, string json, string error) = RunCli(
            "health", "--mode", mode, "--validation-gate", validationGate, "--format", "json");
        using var document = JsonDocument.Parse(json);
        string kind = document.RootElement.GetProperty("kind").GetString()!;
        string category = document.RootElement.GetProperty("error").GetProperty("category").GetString()!;

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(2));
            Assert.That(error, Is.Empty);
            Assert.That(kind, Is.EqualTo("command_error"));
            Assert.That(category, Is.EqualTo("invalid-validation-gate"));
        });
    }

    private static string CreateEmptyBaseline()
    {
        string path = Path.Combine(Path.GetTempPath(), $"health-validation-gate-{Guid.NewGuid():N}.yml");
        File.WriteAllText(path, "version: 3\nbaseline: {}\nmetric_baselines: []\n");
        return path;
    }

    private static string CreateStaleIgnoredViolationPolicy(string mode)
    {
        string path = Path.Combine(Path.GetTempPath(), $"health-validation-gate-{Guid.NewGuid():N}.yml");
        File.WriteAllText(path, $"""
            version: 1
            name: Health stale ignored violation parity
            layers:
              core:
                namespace: ArchLinterNet.Core
            analysis:
              target_assemblies:
                - ArchLinterNet.Core
              unmatched_ignored_violations: error
            contracts:
              {mode}:
                - name: harmless-with-stale-ignore
                  source: core
                  forbidden: []
                  ignored_violations:
                    - source_type: Does.Not.Exist
                      forbidden_reference: Also.Does.Not.Exist
                      reason: stale
            """);
        return path;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunHealth(
        string policyPath,
        string baselinePath,
        string? profilePath = null,
        string? validationGate = "strict,audit",
        string? changeSnapshotPath = null,
        bool usePreparedReceipts = false)
    {
        List<string> arguments =
        [
            "health", "--policy", policyPath, "--baseline", baselinePath,
            "--mode", "all", "--format", "json", "--execution-context", HealthExecutionContext,
        ];
        if (validationGate is not null)
        {
            arguments.Add("--validation-gate");
            arguments.Add(validationGate);
        }

        if (profilePath is not null)
        {
            arguments.Add("--profile");
            arguments.Add(profilePath);
        }

        if (changeSnapshotPath is not null)
        {
            arguments.Add("--change-snapshot");
            arguments.Add(changeSnapshotPath);
        }

        if (usePreparedReceipts)
        {
            arguments.Add("--use-prepared-receipts");
        }

        return RunCli(arguments.ToArray());
    }

    private static (int ExitCode, string StdOut, string StdErr) RunValidate(
        string policyPath,
        string baselinePath)
    {
        return RunCli(
            "--policy", policyPath,
            "--baseline", baselinePath,
            "--mode", "strict,audit",
            "--format", "json");
    }

    private static JsonElement FindMode(JsonElement outcomes, string mode)
    {
        return outcomes
            .EnumerateArray()
            .Single(outcome => outcome.GetProperty("mode").GetString() == mode);
    }
}
