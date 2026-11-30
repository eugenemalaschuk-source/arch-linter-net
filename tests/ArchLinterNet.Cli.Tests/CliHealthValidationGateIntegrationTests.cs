using System.Text.Json;
using NUnit.Framework;

namespace ArchLinterNet.Cli.Tests;

[TestFixture]
internal sealed class CliHealthValidationGateIntegrationTests : CliIntegrationTestBase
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
            using JsonDocument health = JsonDocument.Parse(healthJson);
            using JsonDocument profile = JsonDocument.Parse(File.ReadAllText(profilePath));
            JsonElement counters = profile.RootElement.GetProperty("Counters");
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(0), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(health.RootElement.GetProperty("schema_id").GetString(),
                    Is.EqualTo("architecture-health/v1"));
                Assert.That(health.RootElement.GetProperty("gate").GetString(), Is.EqualTo("pass"));
                Assert.That(validationOutcomes.GetArrayLength(), Is.EqualTo(2));
                Assert.That(validationOutcomes[0].GetProperty("mode").GetString(), Is.EqualTo("audit"));
                Assert.That(validationOutcomes[1].GetProperty("mode").GetString(), Is.EqualTo("strict"));
                Assert.That(counters.GetProperty("PolicyCompositions").GetInt32(), Is.EqualTo(1));
                Assert.That(counters.GetProperty("ProjectGraphEvaluations").GetInt32(), Is.EqualTo(1));
                Assert.That(counters.GetProperty("ModesEvaluated").GetInt32(), Is.EqualTo(2));
                Assert.That(counters.GetProperty("SnapshotMaterializations").GetInt32(), Is.EqualTo(1));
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
            using JsonDocument health = JsonDocument.Parse(healthJson);
            using JsonDocument validate = JsonDocument.Parse(validateJson);
            using JsonDocument defaultHealth = JsonDocument.Parse(defaultHealthJson);
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");
            JsonElement auditOutcome = FindMode(validationOutcomes, "audit");
            JsonElement strictOutcome = FindMode(validationOutcomes, "strict");

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(1), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(validate.RootElement.GetProperty("results").GetArrayLength(), Is.EqualTo(2));
                Assert.That(defaultHealthExit, Is.EqualTo(1), $"stderr: {defaultHealthError}");
                Assert.That(defaultHealth.RootElement.GetProperty("gate").GetString(), Is.EqualTo("fail"));
                Assert.That(defaultHealth.RootElement.GetProperty("health").GetString(), Is.EqualTo("degrading"));
                Assert.That(health.RootElement.GetProperty("gate").GetString(),
                    Is.EqualTo(defaultHealth.RootElement.GetProperty("gate").GetString()));
                Assert.That(health.RootElement.GetProperty("health").GetString(),
                    Is.EqualTo(defaultHealth.RootElement.GetProperty("health").GetString()));
                Assert.That(auditOutcome.GetProperty("findings").GetArrayLength(), Is.GreaterThan(0));
                Assert.That(strictOutcome.GetProperty("findings").GetArrayLength(), Is.EqualTo(0));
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
            using JsonDocument health = JsonDocument.Parse(healthJson);
            using JsonDocument validate = JsonDocument.Parse(validateJson);
            JsonElement validationOutcomes = health.RootElement
                .GetProperty("report_evidence")
                .GetProperty("validation_outcomes");
            JsonElement strictOutcome = FindMode(validationOutcomes, "strict");
            JsonElement auditOutcome = FindMode(validationOutcomes, "audit");

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(1), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(validate.RootElement.GetProperty("results").GetArrayLength(), Is.EqualTo(2));
                Assert.That(health.RootElement.GetProperty("gate").GetString(), Is.EqualTo("fail"));
                Assert.That(strictOutcome.GetProperty("findings").GetArrayLength(), Is.GreaterThan(0));
                Assert.That(auditOutcome.GetProperty("findings").GetArrayLength(), Is.EqualTo(0));
            });
        }
        finally
        {
            DeleteIfPresent(baselinePath);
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
            using JsonDocument health = JsonDocument.Parse(healthJson);
            using JsonDocument validate = JsonDocument.Parse(validateJson);

            Assert.Multiple(() =>
            {
                Assert.That(healthExit, Is.EqualTo(2), $"stderr: {healthError}");
                Assert.That(validateExit, Is.EqualTo(healthExit), $"stderr: {validateError}");
                Assert.That(health.RootElement.GetProperty("schema_id").GetString(),
                    Is.EqualTo("architecture-health/v1"));
                Assert.That(health.RootElement.GetProperty("gate").GetString(), Is.EqualTo("unassessable"));
                Assert.That(validate.RootElement.GetProperty("results").GetArrayLength(), Is.EqualTo(2));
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
        using JsonDocument document = JsonDocument.Parse(json);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(2));
            Assert.That(error, Is.Empty);
            Assert.That(document.RootElement.GetProperty("kind").GetString(), Is.EqualTo("command_error"));
            Assert.That(document.RootElement.GetProperty("error").GetProperty("category").GetString(),
                Is.EqualTo("invalid-validation-gate"));
        });
    }

    private static string CreateEmptyBaseline()
    {
        string path = Path.Combine(Path.GetTempPath(), $"health-validation-gate-{Guid.NewGuid():N}.yml");
        File.WriteAllText(path, "version: 3\nbaseline: {}\nmetric_baselines: []\n");
        return path;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunHealth(
        string policyPath,
        string baselinePath,
        string? profilePath = null,
        string? validationGate = "strict,audit")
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

        return RunCli(arguments.ToArray());
    }

    private static (int ExitCode, string StdOut, string StdErr) RunValidate(
        string policyPath,
        string baselinePath) => RunCli(
        "--policy", policyPath,
        "--baseline", baselinePath,
        "--mode", "strict,audit",
        "--format", "json");

    private static JsonElement FindMode(JsonElement outcomes, string mode) => outcomes
        .EnumerateArray()
        .Single(outcome => outcome.GetProperty("mode").GetString() == mode);
}
