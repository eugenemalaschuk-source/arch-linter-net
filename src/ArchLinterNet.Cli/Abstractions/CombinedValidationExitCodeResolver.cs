using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Validation;

namespace ArchLinterNet.Cli.Abstractions;

// Shared by command modules so combined validation exit precedence remains one neutral CLI rule.
internal abstract class CombinedValidationExitCodeResolver
{
    internal static int Resolve(
        IReadOnlyList<(string Mode, ValidationOutcome Outcome)> outcomesByMode,
        bool allPassed)
    {
        if (outcomesByMode.Any(pair =>
                pair.Outcome.AssessmentCompletionEvidence?.State == ArchitectureAssessmentCompletionState.Unassessable))
        {
            return CliExitCodes.InvalidArgumentsOrRuntimeError;
        }

        if (outcomesByMode.Any(pair =>
                pair.Outcome.AssessmentCompletionEvidence?.State == ArchitectureAssessmentCompletionState.Fail))
        {
            return CliExitCodes.ValidationFailure;
        }

        return allPassed ? CliExitCodes.Success : CliExitCodes.ValidationFailure;
    }
}
