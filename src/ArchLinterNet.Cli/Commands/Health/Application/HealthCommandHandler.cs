using System.Diagnostics;
using ArchLinterNet.Cli.Abstractions;
using ArchLinterNet.Cli.Commands;
using ArchLinterNet.Cli.Commands.Baseline.Application;
using ArchLinterNet.Cli.Commands.Validate.Application;
using ArchLinterNet.Core.BuildState;
using ArchLinterNet.Core.Change;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.PolicyWeakening;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;

namespace ArchLinterNet.Cli.Commands.Health.Application;

internal sealed class HealthCommandHandler(
    ICliRuntime runtime,
    ICliConsole console,
    IFileSystem fileSystem,
    CancellationToken cancellationToken = default)
{
    private const string HelpText =
        """
        arch-linter-net health — project the canonical architecture-health/v1 summary

        Usage:
          arch-linter-net health --policy <path> --baseline <path> [options]

        Options:
          -p, --policy <path>          Architecture policy (default: architecture/dependencies.arch.yml)
              --baseline <path>        Reviewed exact persistent-debt baseline (required)
          -m, --mode <mode>            strict, audit, or all (default: all)
              --contract <id>          Restrict complete analysis to a contract (repeatable)
              --condition-set <name>   Select policy condition set
              --execution-context <id> Correlate a persisted JSON artifact with its change report
              --external-evidence <binding>
                                      Bind a declared external_evidence requirement to a
                                      repository-local SARIF artifact. Repeatable: id=<id>,
                                      path=<path>[,repository=<value>][,revision=<value>][,scope=<value>]
              --evidence-repository <value>
                                      Current repository identity for external-evidence context
              --evidence-revision <value>
                                      Current source revision for external-evidence context
              --evidence-scope <value>
                                      Current assessment scope for external-evidence context
              --change-snapshot <path>
                                      Write the canonical current change snapshot from this same
                                      immutable analysis session
              --validation-gate <strict,audit>
                                      Use strict,audit validation outcomes from this Health
                                      snapshot as the process exit gate (requires --mode all)
              --base-context <path>    Base effective-policy context JSON (requires --current-context)
              --current-context <path> Current effective-policy context JSON (requires --base-context)
              --ensure-built           Build and receipt-verify before complete candidate collection
              --use-prepared-receipts  Verify producer-published receipts without building or restoring
              --no-restore             Do not restore while ensuring build state
              --configuration <name>   Requested build configuration
              --framework <tfm>        Requested target framework
              --platform <platform>    Requested platform
              --runtime <rid>          Requested runtime identifier
              --profile <path>         Write analysis-profile/v1 counters to a file, stdout, or stderr
          -f, --format <fmt>           human or json (default: human)
          -h, --help                   Show this help message

        Health is a read-only, non-compensating projection of canonical architecture authorities.
        It does not calculate a score, publish badges, render pull requests, or emit SARIF.

        Exit codes:
          0   Selected gate passed (Health gate by default)
          1   Selected gate failed
          2   Selected gate is unassessable, or arguments/contexts/policy/runtime are invalid
        """;

    public int Execute(
        ArchitectureAnalysisCommandOptions options,
        string? executionContext = null,
        IReadOnlyList<SarifEvidenceArtifactReference>? externalEvidenceArtifacts = null,
        SarifEvidenceAssessmentContext? externalEvidenceAssessmentContext = null,
        string? externalEvidenceParseError = null,
        string? changeSnapshotOutput = null,
        string? validationGate = null)
    {
        if (options.ShowHelp)
        {
            console.Out.WriteLine(HelpText);
            return CliExitCodes.Success;
        }

        if (!TryPrepareExecution(
                options,
                executionContext,
                externalEvidenceArtifacts,
                externalEvidenceParseError,
                changeSnapshotOutput,
                validationGate,
                out (string Name, string? Path)[] profileDeclaredInputs))
        {
            return CliExitCodes.InvalidArgumentsOrRuntimeError;
        }

        ValidationTiming? timing = options.ProfileDestination is not null
            ? ValidationTiming.CreateForAnalysisProfile()
            : null;
        long allocatedBytesAtStart = timing is null
            ? 0
            : GC.GetTotalAllocatedBytes(precise: false);

        try
        {
            ArchitectureHealthRequest healthRequest = new()
            {
                DebtGate = ArchitectureAnalysisCommandSupport.CreateDebtGateRequest(options, fileSystem, cancellationToken),
                ExecutionContext = executionContext,
                ExternalEvidenceArtifacts = externalEvidenceArtifacts ?? Array.Empty<SarifEvidenceArtifactReference>(),
                ExternalEvidenceAssessmentContext = externalEvidenceAssessmentContext,
            };
            ArchitectureHealthOutcome? outcome = changeSnapshotOutput is null
                ? runtime.EvaluateHealth(healthRequest, timing)
                : EvaluateWithChangeSnapshot(options, healthRequest, changeSnapshotOutput, fileSystem, timing);
            if (outcome is null)
            {
                return CliExitCodes.InvalidArgumentsOrRuntimeError;
            }

            int exitCode = ResolveExitCode(outcome, validationGate);

            console.Out.WriteLine(options.Format == "json"
                ? runtime.FormatHealthAsJson(outcome)
                : runtime.FormatHealthAsHuman(outcome));

            (string Name, string? Path)[] profileTrustedInputs =
                AnalysisProfilePublisher.CreateTrustedInputManifest(outcome.AnalysisInputs, profileDeclaredInputs);
            if (!AnalysisProfilePublisher.TryValidateDestination(options.ProfileDestination, console, profileTrustedInputs))
            {
                return CliExitCodes.InvalidArgumentsOrRuntimeError;
            }

            AnalysisProfilePublisher.Write(
                options.ProfileDestination,
                console,
                fileSystem,
                outcome.AnalysisCounters,
                exitCode switch
                {
                    CliExitCodes.Success => AnalysisProfileCompletionStatus.Success,
                    CliExitCodes.ValidationFailure => AnalysisProfileCompletionStatus.ValidationFailure,
                    _ => AnalysisProfileCompletionStatus.PreparationFailure,
                },
                new AnalysisProfilePublicationOptions(
                    timing,
                    timing is null ? null : CaptureMeasurements(allocatedBytesAtStart)),
                profileTrustedInputs);

            return exitCode;
        }
        catch (OperationCanceledException)
        {
            CliErrorOutputWriter.Write(console, options.Format, "cancelled", "Architecture health evaluation was cancelled.");
            return CliExitCodes.InvalidArgumentsOrRuntimeError;
        }
        catch (Exception exception)
        {
            CliErrorOutputWriter.Write(console, options.Format, "architecture-health-error", $"Architecture health error: {exception.Message}");
            return CliExitCodes.InvalidArgumentsOrRuntimeError;
        }
    }

    private bool TryPrepareExecution(
        ArchitectureAnalysisCommandOptions options,
        string? executionContext,
        IReadOnlyList<SarifEvidenceArtifactReference>? externalEvidenceArtifacts,
        string? externalEvidenceParseError,
        string? changeSnapshotOutput,
        string? validationGate,
        out (string Name, string? Path)[] profileDeclaredInputs)
    {
        profileDeclaredInputs = Array.Empty<(string Name, string? Path)>();
        if (changeSnapshotOutput is not null && string.IsNullOrWhiteSpace(changeSnapshotOutput))
        {
            CliErrorOutputWriter.Write(
                console, options.Format, "invalid-change-snapshot",
                "--change-snapshot must name a non-empty file path.");
            return false;
        }

        if (!TryValidateValidationGate(options, validationGate))
        {
            return false;
        }

        if (!TryValidateRequest(options, executionContext, externalEvidenceParseError))
        {
            return false;
        }

        profileDeclaredInputs = CreateProfileDeclaredInputs(options, externalEvidenceArtifacts);
        if (!AnalysisProfilePublisher.TryValidateDestination(options.ProfileDestination, console, profileDeclaredInputs))
        {
            return false;
        }

        return TryValidateChangeSnapshotOutput(
            options, externalEvidenceArtifacts, changeSnapshotOutput);
    }

    private bool TryValidateValidationGate(
        ArchitectureAnalysisCommandOptions options,
        string? validationGate)
    {
        if (validationGate is null)
        {
            return true;
        }

        if (validationGate == "strict,audit" && options.Mode == "all")
        {
            return true;
        }

        CliErrorOutputWriter.Write(
            console,
            options.Format,
            "invalid-validation-gate",
            "--validation-gate supports only 'strict,audit' and requires --mode all.");
        return false;
    }

    private static int ResolveExitCode(
        ArchitectureHealthOutcome outcome,
        string? validationGate)
    {
        if (validationGate is null)
        {
            return outcome.Gate switch
            {
                ArchitectureHealthGate.Pass => CliExitCodes.Success,
                ArchitectureHealthGate.Fail => CliExitCodes.ValidationFailure,
                ArchitectureHealthGate.Unassessable => CliExitCodes.InvalidArgumentsOrRuntimeError,
                _ => CliExitCodes.InvalidArgumentsOrRuntimeError,
            };
        }

        if (outcome.ValidationOutcomes.Count != 2
            || outcome.ValidationOutcomes[0].Mode != "strict"
            || outcome.ValidationOutcomes[1].Mode != "audit")
        {
            throw new InvalidOperationException(
                "Health did not produce both ordered strict and audit validation receipts for the requested exit gate.");
        }

        (string Mode, ValidationOutcome Outcome)[] outcomesByMode = outcome.ValidationOutcomes
            .Select(validation => (validation.Mode, validation.Outcome))
            .ToArray();
        bool allPassed = outcomesByMode.All(validation => validation.Outcome.Passed);
        return ValidateCommandExecution.ResolveCombinedValidationExitCode(outcomesByMode, allPassed);
    }

    private bool TryValidateRequest(
        ArchitectureAnalysisCommandOptions options,
        string? executionContext,
        string? externalEvidenceParseError)
    {
        return BaselineCommandGuards.TryValidateMode(console, options.Format, options.Mode)
            && TryValidateFormat(options.Format)
            && TryValidateExecutionContext(executionContext, options.Format)
            && TryValidateExternalEvidenceParseError(externalEvidenceParseError, options.Format)
            && BaselineCommandGuards.TryRequireBaselinePath(console, options.Format, "health", options.BaselinePath)
            && BaselineCommandGuards.TryValidatePolicyFile(console, fileSystem, options.Format, options.PolicyPath)
            && BaselineCommandGuards.TryValidateBaselineFile(
                console, fileSystem, options.Format, options.BaselinePath ?? string.Empty)
            && ArchitectureAnalysisCommandSupport.TryValidateContexts(console, fileSystem, options);
    }

    private static (string Name, string? Path)[] CreateProfileDeclaredInputs(
        ArchitectureAnalysisCommandOptions options,
        IReadOnlyList<SarifEvidenceArtifactReference>? externalEvidenceArtifacts)
    {
        return AnalysisProfilePublisher.CreateTrustedInputManifest(
            ArchitectureAnalysisInputPaths.Empty,
            [
                ("--policy", (string?)options.PolicyPath),
                ("--baseline", options.BaselinePath),
                ("--base-context", options.BaseContextPath),
                ("--current-context", options.CurrentContextPath),
                ("--public-api-approval", options.PublicApiApprovalPath),
                .. (externalEvidenceArtifacts ?? Array.Empty<SarifEvidenceArtifactReference>())
                    .Select(artifact => ("--external-evidence", (string?)artifact.Path)),
            ]);
    }

    private bool TryValidateChangeSnapshotOutput(
        ArchitectureAnalysisCommandOptions options,
        IReadOnlyList<SarifEvidenceArtifactReference>? externalEvidenceArtifacts,
        string? changeSnapshotOutput)
    {
        if (changeSnapshotOutput is null)
        {
            return true;
        }

        (string Name, string? Path)[] changeInputs =
        [
            ("--policy", options.PolicyPath),
            ("--baseline", options.BaselinePath),
            ("--base-context", options.BaseContextPath),
            ("--current-context", options.CurrentContextPath),
            ("--public-api-approval", options.PublicApiApprovalPath),
            .. (externalEvidenceArtifacts ?? Array.Empty<SarifEvidenceArtifactReference>())
                .Select(artifact => ("--external-evidence", (string?)artifact.Path)),
        ];
        string? collision = FindOutputCollision(changeSnapshotOutput, changeInputs);
        if (collision is null)
        {
            return true;
        }

        console.Error.WriteLine(collision);
        return false;
    }

    internal int ExecuteRevalidatePublication(HealthRevalidatePublicationCommandOptions options) =>
        new HealthRevalidatePublicationCommandHandler(console, fileSystem).Execute(options);

    private ArchitectureHealthOutcome EvaluateWithChangeSnapshot(
        ArchitectureAnalysisCommandOptions options,
        ArchitectureHealthRequest healthRequest,
        string changeSnapshotOutput,
        IFileSystem outputFileSystem,
        ValidationTiming? timing)
    {
        using (timing?.Measure("total"))
        {
            ArchitectureDebtGateRequest debtGateRequest = healthRequest.DebtGate;
            using ArchitectureAnalysisSnapshot snapshot = runtime.CreateSnapshot(
                new AnalysisSnapshotRequest
                {
                    PolicyPath = debtGateRequest.PolicyPath,
                    BaselinePath = debtGateRequest.BaselinePath,
                    ConditionSetName = debtGateRequest.ConditionSetName,
                    ContractIds = debtGateRequest.ContractIds,
                    PreparationMode = debtGateRequest.PreparationMode,
                    UsePreparedArtifacts = debtGateRequest.UsePreparedArtifacts,
                    NoRestore = debtGateRequest.NoRestore,
                    RequestedConfiguration = debtGateRequest.RequestedConfiguration,
                    RequestedTargetFramework = debtGateRequest.RequestedTargetFramework,
                    RequestedPlatform = debtGateRequest.RequestedPlatform,
                    RequestedRuntimeIdentifier = debtGateRequest.RequestedRuntimeIdentifier,
                    IncludeRepositoryMetrics = true,
                    CancellationToken = debtGateRequest.CancellationToken,
                },
                timing);

            ArchitectureHealthOutcome outcome = runtime.EvaluateHealth(healthRequest, snapshot, timing);
            string changeMode = options.Mode == "audit" ? "audit" : "strict";
            ValidationOutcome validation = outcome.ValidationOutcomes
                .FirstOrDefault(candidate => candidate.Mode == changeMode)?.Outcome
                ?? throw new InvalidOperationException(
                    $"Health did not produce the '{changeMode}' validation receipt required for the change snapshot.");

            BaselineVerifyOutcome baseline = runtime.VerifyBaseline(
                new BaselineVerifyRequest
                {
                    PolicyPath = debtGateRequest.PolicyPath,
                    BaselinePath = debtGateRequest.BaselinePath,
                    Mode = changeMode,
                    ConditionSetName = debtGateRequest.ConditionSetName,
                    ContractIds = debtGateRequest.ContractIds,
                    PreparationMode = debtGateRequest.PreparationMode,
                    NoRestore = debtGateRequest.NoRestore,
                    RequestedConfiguration = debtGateRequest.RequestedConfiguration,
                    RequestedTargetFramework = debtGateRequest.RequestedTargetFramework,
                    RequestedPlatform = debtGateRequest.RequestedPlatform,
                    RequestedRuntimeIdentifier = debtGateRequest.RequestedRuntimeIdentifier,
                    CancellationToken = debtGateRequest.CancellationToken,
                },
                snapshot);
            if (!baseline.Succeeded)
            {
                string detail = baseline.PreflightDiagnostics.Count == 0
                    ? "baseline candidates were not complete"
                    : "baseline build-state preflight was blocked";
                throw new InvalidOperationException($"Could not create architecture change snapshot: {detail}.");
            }

            ArchitectureChangeSnapshot changeSnapshot = runtime.CreateChangeSnapshot(
                snapshot,
                changeMode,
                validation,
                baseline,
                options.ConditionSetName);
            outputFileSystem.WriteAllText(
                changeSnapshotOutput,
                ArchitectureChangeReports.SerializeSnapshot(changeSnapshot));
            return outcome;
        }
    }

    private static AnalysisProfileMeasurements CaptureMeasurements(long allocatedBytesAtStart)
    {
        long peakWorkingSetBytes = Process.GetCurrentProcess().PeakWorkingSet64;
        return new AnalysisProfileMeasurements
        {
            PeakWorkingSetBytes = peakWorkingSetBytes > 0 ? peakWorkingSetBytes : null,
            AllocatedBytesTotal = Math.Max(0, GC.GetTotalAllocatedBytes(precise: false) - allocatedBytesAtStart),
        };
    }

    private static string? FindOutputCollision(
        string outputPath,
        params (string Name, string? Path)[] inputPaths)
    {
        string output;
        try
        {
            output = Path.GetFullPath(outputPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return $"--change-snapshot destination '{outputPath}' is not a valid file path";
        }

        foreach ((string name, string? inputPath) in inputPaths)
        {
            if (inputPath is null)
            {
                continue;
            }

            string protectedPath;
            try
            {
                protectedPath = Path.GetFullPath(inputPath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            {
                continue;
            }

            if (string.Equals(output, protectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return $"--change-snapshot destination '{outputPath}' matches {name} input '{inputPath}'";
            }
        }

        return null;
    }

    private bool TryValidateFormat(string format)
    {
        if (format is "human" or "json")
        {
            return true;
        }

        CliErrorOutputWriter.Write(console, format, "invalid-format", "Invalid format. Use 'human' or 'json'.");
        return false;
    }

    private bool TryValidateExecutionContext(string? executionContext, string format)
    {
        if (executionContext is null || !string.IsNullOrWhiteSpace(executionContext))
        {
            return true;
        }

        CliErrorOutputWriter.Write(console, format, "invalid-execution-context", "--execution-context must not be blank.");
        return false;
    }

    private bool TryValidateExternalEvidenceParseError(string? parseError, string format)
    {
        if (parseError is null)
        {
            return true;
        }

        CliErrorOutputWriter.Write(console, format, "invalid-external-evidence", parseError);
        return false;
    }

}
