using System.Text.Json;
using System.Text.Json.Nodes;
using ArchLinterNet.Cli.Abstractions;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;

namespace ArchLinterNet.Cli.Commands.Validate.Application;

// Composes JSON and SARIF documents from immutable validation outcomes. Sink lifecycle and
// publication remain exclusively owned by ReportCoordinator.
internal sealed class StructuredReportRenderer
{
    private const string FormatJson = "json";
    private const string FormatSarif = "sarif";
    private const string ResultsPropertyName = "results";
    private const string DriverPropertyName = "driver";
    private const string RulesPropertyName = "rules";
    private const string ImportedRuleIdPrefix = "external-evidence:";

    private readonly ICliRuntime _runtime;

    public StructuredReportRenderer(ICliRuntime runtime)
    {
        _runtime = runtime;
    }

    internal string Render(
        string format,
        bool isSingleMode,
        IReadOnlyList<(string Mode, ValidationOutcome Outcome)> outcomesByMode,
        CancellationToken cancellationToken = default)
    {
        return format switch
        {
            FormatJson => isSingleMode
                ? FormatSingleJson(outcomesByMode[0].Mode, outcomesByMode[0].Outcome, cancellationToken)
                : FormatCombinedJson(outcomesByMode, cancellationToken),
            FormatSarif => isSingleMode
                ? FormatSingleSarif(outcomesByMode[0].Mode, outcomesByMode[0].Outcome, cancellationToken)
                : FormatCombinedSarif(outcomesByMode, cancellationToken),
            _ => throw new ArgumentException($"Unsupported structured report format: {format}", nameof(format)),
        };
    }

    private string FormatSingleJson(string mode, ValidationOutcome outcome, CancellationToken cancellationToken = default) =>
        FormatJsonContent(mode, outcome, cancellationToken);

    private string FormatCombinedJson(
        IReadOnlyList<(string Mode, ValidationOutcome Outcome)> outcomesByMode,
        CancellationToken cancellationToken = default)
    {
        JsonArray results = new();
        foreach ((string mode, ValidationOutcome outcome) in outcomesByMode)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(JsonNode.Parse(FormatJsonContent(mode, outcome, cancellationToken)));
        }

        return new JsonObject { [ResultsPropertyName] = results }.ToJsonString();
    }

    private string FormatSingleSarif(string mode, ValidationOutcome outcome, CancellationToken cancellationToken = default) =>
        FormatSarifContent(mode, outcome, cancellationToken);

    private string FormatCombinedSarif(
        IReadOnlyList<(string Mode, ValidationOutcome Outcome)> outcomesByMode,
        CancellationToken cancellationToken = default)
    {
        JsonArray runs = new();
        foreach ((string mode, ValidationOutcome outcome) in outcomesByMode)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonNode? document = JsonNode.Parse(FormatSarifContent(mode, outcome, cancellationToken));
            foreach (JsonNode? run in document?["runs"]?.AsArray() ?? new JsonArray())
            {
                runs.Add(run?.DeepClone());
            }
        }

        return new JsonObject { ["version"] = "2.1.0", ["runs"] = runs }.ToJsonString();
    }

    // cancellationToken defaults to None so RenderReportContent (which must always complete a
    // render regardless of the real cancellation state — see its own comment) keeps working
    // unchanged; every other caller passes the live token through, checked per violation inside
    // the widest FormatResultForCiArtifacts overload — the dominant contributor to a large
    // report's size, not just before/after this call.
    private string FormatJsonContent(string mode, ValidationOutcome outcome, CancellationToken cancellationToken = default)
    {
        string result = _runtime.FormatResultForCiArtifacts(
            mode, outcome.Passed, outcome.Violations, outcome.Cycles, outcome.CycleFindings, outcome.CoverageFindings,
            outcome.UnmatchedIgnoredViolations,
            outcome.PolicyConsistencyConfig == "off" ? Array.Empty<PolicyConsistencyDiagnostic>() : outcome.PolicyConsistencyFindings,
            outcome.CoverageSummaries, outcome.ClassificationConflicts, outcome.ClassificationMetadataFailures,
            outcome.ClassificationRoles, outcome.ClassificationPathDeferred, outcome.PreflightDiagnostics,
            outcome.SourceExpansion, outcome.SubtractiveMatcherParticipation, cancellationToken);

        result = outcome.Waivers.Count == 0
            ? result
            : ArchitectureDiagnosticFormatter.AddWaiversToCiArtifacts(result, outcome.Waivers);
        result = ArchitectureDiagnosticFormatter.AddPolicyInventoryToCiArtifacts(result, outcome.PolicyInventory);
        result = AddImportedDiagnosticsToJson(result, outcome.ImportedDiagnosticFindings);
        result = AddCanonicalAnnotationDiagnosticsToJson(result, outcome.CanonicalAnnotationDiagnostics);
        result = AddRepositoryMetricsToJson(result, outcome.RepositoryMetrics);

        return ReportApplicabilityRenderer.AddAssessmentCompletionToJson(
            result, outcome.AssessmentCompletionEvidence, outcome.ApplicabilityProjection);
    }

    private static string AddRepositoryMetricsToJson(string json, RepositoryMetricsSnapshot? metrics)
    {
        if (metrics is null)
        {
            return json;
        }

        JsonNode document = JsonNode.Parse(json)
            ?? throw new InvalidOperationException("The validation JSON report was empty.");
        if (document is not JsonObject payload)
        {
            throw new InvalidOperationException("The validation JSON report was not an object.");
        }

        payload["repository_metrics"] = JsonNode.Parse(RepositoryMetricsJson.Serialize(metrics));
        return payload.ToJsonString();
    }

    private static string AddCanonicalAnnotationDiagnosticsToJson(
        string json,
        IReadOnlyCollection<ArchitectureCanonicalAnnotationDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            return json;
        }

        JsonNode document = JsonNode.Parse(json)
            ?? throw new InvalidOperationException("The validation JSON report was empty.");
        if (document is not JsonObject payload)
        {
            throw new InvalidOperationException("The validation JSON report was not an object.");
        }

        payload["canonical_annotation_diagnostics"] = JsonSerializer.SerializeToNode(
            ArchitectureDiagnosticFormatter.BuildCanonicalAnnotationDiagnosticsJson(diagnostics));
        return payload.ToJsonString();
    }

    // Additive side-channel, mirroring how applicability_findings is already added to the JSON
    // payload above rather than merged into the native "violations" array — imported diagnostics
    // are ArchitectureFinding-normalized (like applicability), not ArchitectureViolation-shaped.
    private static string AddImportedDiagnosticsToJson(string json, IReadOnlyList<ArchitectureFinding> findings)
    {
        if (findings.Count == 0)
        {
            return json;
        }

        JsonNode document = JsonNode.Parse(json)
            ?? throw new InvalidOperationException("The validation JSON report was empty.");
        if (document is not JsonObject payload)
        {
            throw new InvalidOperationException("The validation JSON report was not an object.");
        }

        JsonArray result = new();
        foreach (ArchitectureFinding finding in findings)
        {
            result.Add(JsonSerializer.SerializeToNode(
                ArchitectureDiagnosticFormatter.FormatNormalizedFindingForJson(finding)));
        }

        payload["imported_diagnostics"] = result;
        return payload.ToJsonString();
    }

    private string FormatSarifContent(string mode, ValidationOutcome outcome, CancellationToken cancellationToken = default)
    {
        string result = _runtime.FormatResultAsSarif(
            mode, outcome.Violations, outcome.Cycles, outcome.CycleFindings, outcome.PreflightDiagnostics,
            outcome.CoverageSummaries, outcome.SourceExpansion, outcome.SubtractiveMatcherParticipation, cancellationToken);
        bool hasAnnotations = outcome.CanonicalAnnotationDiagnostics.Count > 0;
        bool hasApplicability = outcome.ApplicabilityProjection is not null;
        SarifRuleRegistry? registry = null;
        if (outcome.ImportedDiagnosticFindings.Count > 0)
        {
            registry = new SarifRuleRegistry();
            result = AddImportedDiagnosticsToSarif(result, outcome.ImportedDiagnosticFindings, registry,
                finalizeRules: !hasAnnotations && !hasApplicability, cancellationToken);
        }

        if (hasAnnotations)
        {
            registry ??= new SarifRuleRegistry();
            result = AddCanonicalAnnotationDiagnosticsToSarif(result, outcome.CanonicalAnnotationDiagnostics, registry,
                finalizeRules: !hasApplicability, cancellationToken);
        }

        return ReportApplicabilityRenderer.AddAssessmentCompletionToSarif(
            result, outcome.AssessmentCompletionEvidence, outcome.ApplicabilityProjection, registry, cancellationToken);
    }

    private static string AddCanonicalAnnotationDiagnosticsToSarif(
        string json,
        IReadOnlyCollection<ArchitectureCanonicalAnnotationDiagnostic> diagnostics,
        SarifRuleRegistry registry,
        bool finalizeRules,
        CancellationToken cancellationToken)
    {
        JsonNode document = JsonNode.Parse(json)
            ?? throw new InvalidOperationException("The SARIF report was empty.");
        JsonObject run = document["runs"]?.AsArray().FirstOrDefault()?.AsObject()
            ?? throw new InvalidOperationException("The SARIF report contained no run.");
        JsonArray results = run["results"]?.AsArray() ?? new JsonArray();
        run["results"] = results;
        JsonObject driver = run["tool"]?["driver"]?.AsObject()
            ?? throw new InvalidOperationException("The SARIF report contained no tool driver.");
        JsonArray rules = driver["rules"]?.AsArray() ?? new JsonArray();
        driver["rules"] = rules;
        registry.Seed(rules, cancellationToken);

        foreach (ArchitectureCanonicalAnnotationDiagnostic diagnostic in diagnostics
                     .OrderBy(value => value.Subject, StringComparer.Ordinal)
                     .ThenBy(value => value.Code, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string ruleId = "canonical-annotation:" + diagnostic.Code;
            int ruleIndex = registry.Register(rules, ruleId, diagnostic.Code);

            results.Add(new JsonObject
            {
                ["ruleId"] = ruleId,
                ["ruleIndex"] = ruleIndex,
                ["level"] = "note",
                ["message"] = new JsonObject { ["text"] = $"{diagnostic.Subject}: {diagnostic.Message}" },
                ["properties"] = new JsonObject
                {
                    ["category"] = "canonical-annotation",
                    ["subject"] = diagnostic.Subject,
                    ["diagnosticCode"] = diagnostic.Code,
                    ["evidenceSources"] = JsonSerializer.SerializeToNode(diagnostic.EvidenceSources)
                }
            });
        }

        if (finalizeRules)
        {
            registry.SortAndRemap(rules, results, cancellationToken);
        }

        return document.ToJsonString();
    }

    // Reuses the Core SARIF formatter (the same one ArchitectureExternalEvidenceBinder's caller
    // chain already produces trusted findings through) to build the imported-diagnostics results
    // and rules, then merges them into the existing run the same way AddApplicabilityFindingsToSarifRun
    // merges applicability results — never hand-building an imported diagnostic's SARIF shape here.
    private string AddImportedDiagnosticsToSarif(
        string json,
        IReadOnlyList<ArchitectureFinding> findings,
        SarifRuleRegistry registry,
        bool finalizeRules,
        CancellationToken cancellationToken)
    {
        JsonNode document = JsonNode.Parse(json)
            ?? throw new InvalidOperationException("The validation SARIF report was empty.");
        if (document is not JsonObject payload)
        {
            throw new InvalidOperationException("The validation SARIF report was not an object.");
        }

        JsonArray runs = payload["runs"] as JsonArray ?? new JsonArray();
        if (payload["runs"] is null)
        {
            payload["runs"] = runs;
        }

        if (runs.Count == 0)
        {
            runs.Add(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    [DriverPropertyName] = new JsonObject { ["name"] = "arch-linter-net", [RulesPropertyName] = new JsonArray() },
                },
                [ResultsPropertyName] = new JsonArray(),
            });
        }

        string importedSarif = ArchitectureSarifFormatter.FormatFindingsAsSarif(
            findings, _runtime.Version, cancellationToken);
        JsonObject importedPayload = (JsonNode.Parse(importedSarif) as JsonObject)!;
        JsonObject importedRun = (importedPayload["runs"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()
            ?? new JsonObject();
        JsonArray importedResults = importedRun[ResultsPropertyName] as JsonArray ?? new JsonArray();
        JsonArray importedRules = ((importedRun["tool"] as JsonObject)?[DriverPropertyName] as JsonObject)?[RulesPropertyName]
            as JsonArray ?? new JsonArray();

        NamespaceImportedRuleIds(importedResults, importedRules);
        MergeImportedDiagnosticsIntoRun(
            (JsonObject)runs[0]!, importedResults, importedRules, registry, finalizeRules, cancellationToken);
        return payload.ToJsonString();
    }

    private static void NamespaceImportedRuleIds(JsonArray results, JsonArray rules)
    {
        foreach (JsonObject ruleObject in rules.OfType<JsonObject>())
        {
            string? id = ruleObject["id"]?.GetValue<string>();
            if (id is not null)
            {
                ruleObject["id"] = ImportedRuleIdPrefix + id;
            }
        }

        foreach (JsonObject resultObject in results.OfType<JsonObject>())
        {
            string? ruleId = resultObject["ruleId"]?.GetValue<string>();
            if (ruleId is not null)
            {
                resultObject["ruleId"] = ImportedRuleIdPrefix + ruleId;
            }
        }
    }

    private static void MergeImportedDiagnosticsIntoRun(
        JsonObject run,
        JsonArray importedResults,
        JsonArray importedRules,
        SarifRuleRegistry registry,
        bool finalizeRules,
        CancellationToken cancellationToken)
    {
        JsonArray results = run[ResultsPropertyName] as JsonArray ?? new JsonArray();
        run[ResultsPropertyName] = results;

        JsonObject tool = run["tool"] as JsonObject ?? new JsonObject();
        run["tool"] = tool;
        JsonObject driver = tool[DriverPropertyName] as JsonObject ?? new JsonObject();
        tool[DriverPropertyName] = driver;
        JsonArray rules = driver[RulesPropertyName] as JsonArray ?? new JsonArray();
        driver[RulesPropertyName] = rules;
        registry.Seed(rules, cancellationToken);

        foreach (JsonObject descriptor in importedRules.OfType<JsonObject>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            registry.RegisterImported(rules, descriptor);
        }

        foreach (JsonNode? result in importedResults)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonNode? mergedResult = result?.DeepClone();
            if (mergedResult is JsonObject importedResult)
            {
                registry.RebaseImportedIndex(importedResult);
            }

            results.Add(mergedResult);
        }

        if (finalizeRules)
        {
            registry.SortAndRemap(rules, results, cancellationToken);
        }
    }



    internal string RenderReportContent(
        string format,
        bool isSingleMode,
        IReadOnlyList<(string Mode, ValidationOutcome Outcome)> outcomesByMode)
    {
        return Render(format, isSingleMode, outcomesByMode);
    }
}
