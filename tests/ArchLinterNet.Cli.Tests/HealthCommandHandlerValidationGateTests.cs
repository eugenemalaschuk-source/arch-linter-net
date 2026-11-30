using System.Text.Json;
using ArchLinterNet.Cli.Commands.Health.Application;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;

namespace ArchLinterNet.Cli.Tests;

[TestFixture]
internal sealed class HealthCommandHandlerValidationGateTests : CliArchitectureTestBase
{
    [Test]
    public void ValidationGate_FailsWhenAuditFailsEvenIfHealthGatePasses()
    {
        ValidationOutcome strictOutcome = CreateValidationOutcome(passed: true);
        ValidationOutcome auditOutcome = CreateValidationOutcome(passed: false);
        ArchitectureHealthOutcome healthOutcome = new(
            new ArchitectureHealthSummary(
                ArchitectureHealthSummary.CurrentSchemaId,
                ArchitectureHealthGate.Pass,
                ArchitectureHealthState.Degrading,
                [new ArchitectureHealthDimension(
                    "audit_evidence",
                    ArchitectureHealthDimensionState.Degrading,
                    [new ArchitectureHealthReason("audit_validation_finding")])]),
            [
                new ArchitectureHealthValidationOutcome("strict", strictOutcome),
                new ArchitectureHealthValidationOutcome("audit", auditOutcome),
            ],
            new ArchitectureDebtGateOutcome(
                Succeeded: true,
                Passed: true,
                new ArchitectureDebtGateEvaluation(true, "all", []),
                new BaselineVerifyOutcome(true, true, [], [], [], [], [])));
        FakeCliRuntime runtime = new() { ForcedHealthOutcome = healthOutcome };
        FakeCliConsole console = new();
        HealthCommandHandler handler = new(runtime, console, new FakeFileSystem(exists: true));
        ArchitectureAnalysisCommandOptions options = new(
            "policy.yml",
            "baseline.yml",
            "all",
            null,
            "json",
            [],
            null,
            null,
            ShowHelp: false,
            EnsureBuilt: false,
            UsePreparedArtifacts: false,
            NoRestore: false,
            Configuration: null,
            TargetFramework: null,
            Platform: null,
            RuntimeIdentifier: null);

        int exitCode = handler.Execute(options, validationGate: "strict,audit");
        using var document = JsonDocument.Parse(console.StdOut);
        string schemaId = document.RootElement.GetProperty("schema_id").GetString()!;
        string gate = document.RootElement.GetProperty("gate").GetString()!;
        string health = document.RootElement.GetProperty("health").GetString()!;

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(CliExitCodes.ValidationFailure));
            Assert.That(schemaId, Is.EqualTo("architecture-health/v1"));
            Assert.That(gate, Is.EqualTo("pass"));
            Assert.That(health, Is.EqualTo("degrading"));
            Assert.That(runtime.LastHealthRequest?.DebtGate.Mode, Is.EqualTo("all"));
        });
    }

    private static ValidationOutcome CreateValidationOutcome(bool passed)
    {
        return new ValidationOutcome(
            Passed: passed,
            Violations: [],
            Cycles: [],
            CoverageFindings: [],
            CoverageConfig: "off",
            UnmatchedIgnoredViolations: [],
            UnmatchedIgnoredViolationsConfig: "off",
            PolicyConsistencyFindings: [],
            PolicyConsistencyConfig: "off",
            CoverageSummaries: [],
            ClassificationConflicts: [],
            ClassificationMetadataFailures: []);
    }
}
