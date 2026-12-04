using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;

namespace ArchLinterNet.Cli.Tests;

[TestFixture]
public sealed class StructuredSarifCompositionTests
{
    private const string Mode = "strict";
    private const string ArtifactHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const int SourceCount = 4;
    private const int Warmups = 3;
    private const int Repetitions = 7;

    private static readonly (int Findings, int Rules)[] _shapes =
    [
        (32, 1), (32, 32),
        (128, 1), (128, 128),
        (512, 1), (512, 32), (512, 128), (512, 512),
    ];

    private static IEnumerable<TestCaseData> ScaleCases =>
        _shapes.Select(shape => new TestCaseData(shape.Findings, shape.Rules));

    [TestCaseSource(nameof(ScaleCases))]
    public void MixedSources_ScaleFindingsAndDistinctRulesIndependently(int findingsPerSource, int rulesPerSource)
    {
        Func<string> render = PrepareRender(CreateScaleOutcome(findingsPerSource, rulesPerSource));
        string sarif = render();
        using var document = JsonDocument.Parse(sarif);
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        string[] ruleIds = RuleIds(run);
        JsonElement[] results = Results(run);
        string[] resultRuleIds = results.Select(result => result.GetProperty("ruleId").GetString()!).ToArray();
        JsonElement[] indexedResults = results.Where(result => result.TryGetProperty("ruleIndex", out _)).ToArray();

        string[] sharedIds = Enumerable.Range(0, rulesPerSource).Select(index => $"shared-{index:D4}").ToArray();
        string[] expected = sharedIds
            .Concat(sharedIds.Select(id => "external-evidence:" + id))
            .Concat(Enumerable.Range(0, rulesPerSource).Select(index => $"canonical-annotation:code-{index:D4}"))
            .Concat(Enumerable.Range(0, rulesPerSource).Select(index => $"applicability-{index:D4}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(ruleIds, Is.EqualTo(expected));
            Assert.That(resultRuleIds, Has.Length.EqualTo(SourceCount * findingsPerSource));
            Assert.That(indexedResults, Has.Length.EqualTo(findingsPerSource));
            foreach (JsonElement result in indexedResults)
            {
                int ruleIndex = result.GetProperty("ruleIndex").GetInt32();
                Assert.That(ruleIndex, Is.InRange(0, ruleIds.Length - 1));
                Assert.That(ruleIds[ruleIndex], Is.EqualTo(result.GetProperty("ruleId").GetString()));
            }

            Assert.That(resultRuleIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), Is.EqualTo(expected));
            Assert.That(resultRuleIds.GroupBy(id => id).Select(group => group.Count()),
                Is.EqualTo(Enumerable.Repeat(findingsPerSource / rulesPerSource, expected.Length)));
            Assert.That(render(), Is.EqualTo(sarif));
        });
    }

    [Test]
    public void MixedSources_PreserveResultOrderPropertiesAndFirstRuleDescriptors()
    {
        using var document = JsonDocument.Parse(PrepareRender(CreateCollisionOutcome())());
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        JsonElement[] results = Results(run);

        Assert.Multiple(() =>
        {
            Assert.That(RuleIds(run), Is.EqualTo(
            [
                "Check", "canonical-annotation:New", "canonical-annotation:existing", "check",
                "external-evidence:Check", "external-evidence:check",
            ]));
            Assert.That(Rules(run).Select(rule => rule.GetProperty("shortDescription").GetProperty("text").GetString()),
                Is.EqualTo(
                [
                    "native shared descriptor", "New", "native annotation descriptor", "topology",
                    "native imported descriptor", "imported external diagnostic",
                ]));
            Assert.That(results.Select(result => result.GetProperty("ruleId").GetString()), Is.EqualTo(
            [
                "Check", "canonical-annotation:existing", "external-evidence:Check",
                "external-evidence:Check", "external-evidence:check",
                "canonical-annotation:New", "canonical-annotation:New", "canonical-annotation:existing",
                "Check", "canonical-annotation:New", "check",
            ]));
            Assert.That(FindingProperties(results[0]).GetProperty("source").GetString(), Is.EqualTo("Native.Shared"));
            Assert.That(FindingProperties(results[3]).GetProperty("logical_evidence_id").GetString(), Is.EqualTo("Check"));
            Assert.That(FindingProperties(results[3]).GetProperty("evidence_provenance")[0]
                .GetProperty("artifact_sha256").GetString(), Is.EqualTo(ArtifactHash));
            Assert.That(results[4].GetProperty("locations")[0].GetProperty("physicalLocation")
                .GetProperty("artifactLocation").GetProperty("uri").GetString(), Is.EqualTo("src/Imported/0001.cs"));
            Assert.That(results[5].GetProperty("properties").GetProperty("subject").GetString(), Is.EqualTo("Annotation.A"));
            Assert.That(results[5].GetProperty("properties").GetProperty("evidenceSources")[0].GetString(),
                Is.EqualTo("Example.AnnotationAttribute"));
            Assert.That(results[6].GetProperty("properties").GetProperty("subject").GetString(), Is.EqualTo("Annotation.B"));
            Assert.That(FindingProperties(results[8]).GetProperty("reason_code").GetString(),
                Is.EqualTo(ArchitectureApplicabilityReasonCodes.UnmappedSubject));
            Assert.That(FindingProperties(results[10]).GetProperty("provenance").GetProperty("control_identity").GetString(),
                Is.EqualTo("Applicability.C"));
            Assert.That(run.GetProperty("properties").GetProperty("arch_linter_net.assessment_completion")
                .GetProperty("state").GetString(), Is.EqualTo("unassessable"));
        });
    }

    [Test]
    public void MixedSources_ResolveEveryEmittedRuleIndexAgainstTheFinalTable()
    {
        using var document = JsonDocument.Parse(PrepareRender(CreateCollisionOutcome())());
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        string[] ruleIds = RuleIds(run);
        JsonElement[] results = Results(run);

        Assert.That(results.Select((result, index) => (result, index))
            .Where(item => item.result.TryGetProperty("ruleIndex", out _))
            .Select(item => item.index), Is.EqualTo([5, 6, 7]));
        foreach (JsonElement result in results.Where(result => result.TryGetProperty("ruleIndex", out _)))
        {
            int index = result.GetProperty("ruleIndex").GetInt32();
            Assert.That(index, Is.InRange(0, ruleIds.Length - 1));
            Assert.That(ruleIds[index], Is.EqualTo(result.GetProperty("ruleId").GetString()),
                result.GetProperty("message").GetProperty("text").GetString());
        }
    }

    [TestCase(0)]
    [TestCase(99)]
    public void RebaseImportedIndex_UsesFirstDescriptorAndLeavesUnindexedResultsUntouched(int sourceRuleIndex)
    {
        JsonArray rules =
        [
            new JsonObject { ["id"] = "z-native" },
            new JsonObject { ["id"] = "external-evidence:Check", ["name"] = "first descriptor" },
            new JsonObject { ["id"] = "external-evidence:Check", ["name"] = "duplicate descriptor" },
            new JsonObject { ["id"] = "a-native" }
        ];
        SarifRuleRegistry registry = new();
        registry.Seed(rules, CancellationToken.None);
        registry.RegisterImported(rules,
            new JsonObject { ["id"] = "external-evidence:Check", ["name"] = "imported descriptor" });

        var indexedResult = new JsonObject { ["ruleId"] = "external-evidence:Check", ["ruleIndex"] = sourceRuleIndex };
        var unindexedResult = new JsonObject { ["ruleId"] = "external-evidence:Check" };
        registry.RebaseImportedIndex(indexedResult);
        registry.RebaseImportedIndex(unindexedResult);

        var results = new JsonArray { indexedResult, unindexedResult };
        registry.SortAndRemap(rules, results, CancellationToken.None);

        int finalIndex = indexedResult["ruleIndex"]!.GetValue<int>();
        Assert.Multiple(() =>
        {
            Assert.That(rules, Has.Count.EqualTo(4), "the imported duplicate does not replace or append its descriptor");
            Assert.That(rules[finalIndex]!["name"]!.GetValue<string>(), Is.EqualTo("first descriptor"));
            Assert.That(rules[finalIndex]!["id"]!.GetValue<string>(), Is.EqualTo("external-evidence:Check"));
            Assert.That(unindexedResult.ContainsKey("ruleIndex"), Is.False);
        });
    }

    [Test]
    public void SortAndRemap_RepairsStaleExistingIndexUsingRuleId()
    {
        JsonArray rules =
        [
            new JsonObject { ["id"] = "z-native" },
            new JsonObject { ["id"] = "a-native" },
        ];
        SarifRuleRegistry registry = new();
        registry.Seed(rules, CancellationToken.None);
        JsonObject result = new() { ["ruleId"] = "a-native", ["ruleIndex"] = 0 };
        JsonArray results = [result];

        registry.SortAndRemap(rules, results, CancellationToken.None);

        int repairedIndex = result["ruleIndex"]!.GetValue<int>();
        Assert.Multiple(() =>
        {
            Assert.That(rules.Select(rule => rule!["id"]!.GetValue<string>()), Is.EqualTo(["a-native", "z-native"]));
            Assert.That(repairedIndex, Is.EqualTo(0));
            Assert.That(rules[repairedIndex]!["id"]!.GetValue<string>(), Is.EqualTo(result["ruleId"]!.GetValue<string>()));
        });
    }

    [Test]
    public void SortAndRemap_ThrowsWhenIndexedResultHasNoMatchingRuleId()
    {
        JsonArray rules = [new JsonObject { ["id"] = "a-native" }];
        SarifRuleRegistry registry = new();
        registry.Seed(rules, CancellationToken.None);
        JsonArray results = [new JsonObject { ["ruleIndex"] = 0 }];

        Assert.Throws<InvalidOperationException>(() => registry.SortAndRemap(rules, results, CancellationToken.None));
    }

    [Test]
    public void AnnotationsWithoutApplicability_SortRulesAndRemapTheirIndices()
    {
        using var document = JsonDocument.Parse(PrepareRender(CreateAnnotationOnlyOutcome())());
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        string[] ruleIds = RuleIds(run);
        JsonElement[] results = Results(run);
        JsonElement[] indexedResults = results.Where(result => result.TryGetProperty("ruleIndex", out _)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(ruleIds, Is.EqualTo(
            [
                "a-native",
                "canonical-annotation:A",
                "canonical-annotation:Z",
                "external-evidence:Middle",
                "z-native",
            ]));
            Assert.That(indexedResults, Has.Length.EqualTo(2));
            foreach (JsonElement result in indexedResults)
            {
                int ruleIndex = result.GetProperty("ruleIndex").GetInt32();
                Assert.That(ruleIds[ruleIndex], Is.EqualTo(result.GetProperty("ruleId").GetString()));
            }

            Assert.That(results.Single(result => result.GetProperty("ruleId").GetString() == "external-evidence:Middle")
                .TryGetProperty("ruleIndex", out _), Is.False);
        });
    }

    [TestFixture]
    internal sealed class SeededDescriptorTests : ValidateCommandHandlerTestBase
    {
        [Test]
        public void MixedSources_PreserveSeededDuplicatesAndRemapTheirExistingReferences()
        {
            var renderer = new StructuredReportRenderer(new FakeCliRuntime
            {
                ForcedSarif = """
                    {"version":"2.1.0","runs":[{"tool":{"driver":{"name":"fixture","rules":[
                        {"id":"canonical-annotation:New","name":"first"},
                        {"name":"no ID"},
                        {"id":"canonical-annotation:New","name":"second"},
                        {"id":"A","name":"earliest ID"}
                    ]}},"results":[{"ruleId":"canonical-annotation:New","ruleIndex":2},{"ruleId":"A"}]}]}
                    """
            });
            using var document = JsonDocument.Parse(renderer.Render("sarif", true, [(Mode, CreateCollisionOutcome())]));
            JsonElement run = document.RootElement.GetProperty("runs")[0];
            JsonElement[] rules = Rules(run).ToArray();
            JsonElement[] results = Results(run);

            Assert.Multiple(() =>
            {
                Assert.That(rules.Where(rule => rule.TryGetProperty("name", out _))
                    .Select(rule => rule.GetProperty("name").GetString()),
                    Is.EqualTo(["no ID", "earliest ID", "first", "second"]));
                Assert.That(rules[results[0].GetProperty("ruleIndex").GetInt32()].GetProperty("name").GetString(),
                    Is.EqualTo("second"));
                Assert.That(rules[results[4].GetProperty("ruleIndex").GetInt32()].GetProperty("name").GetString(),
                    Is.EqualTo("first"));
                Assert.That(results[1].TryGetProperty("ruleIndex", out _), Is.False);
            });
        }
    }

    [Test]
    [Explicit("Hardware-sensitive renderer evidence for issue #1136.")]
    [NonParallelizable]
    public void CaptureRendererEvidence()
    {
        string? revision = Environment.GetEnvironmentVariable("ARCH_LINTERNET_BENCHMARK_REVISION");
        Assert.That(revision, Is.Not.Null.And.Not.Empty);
        string toolVersion = new Infrastructure.CliRuntime().Version;
        foreach ((int findingsPerSource, int rulesPerSource) in _shapes)
        {
            Func<string> render = PrepareRender(CreateScaleOutcome(findingsPerSource, rulesPerSource));
            for (int warmup = 0; warmup < Warmups; warmup++)
            {
                _ = render();
            }

            (double Milliseconds, long AllocatedBytes)[] samples = new (double Milliseconds, long AllocatedBytes)[Repetitions];
            string sarif = string.Empty;
            for (int index = 0; index < samples.Length; index++)
            {
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                sarif = render();
                TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
                samples[index] = (elapsed.TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            }

            string outputSha256 = Sha256(sarif);
            string canonicalSha256 = CanonicalOutputSha256(sarif);
            int outputUtf16Bytes = sarif.Length * sizeof(char);
            long liveManagedDeltaBytes = MeasureRetainedManagedDelta(render);
            for (int index = 0; index < samples.Length; index++)
            {
                TestContext.Out.WriteLine("SARIF_EVIDENCE " + JsonSerializer.Serialize(new
                {
                    sourceRevision = revision,
                    runtime = RuntimeInformation.FrameworkDescription,
                    os = RuntimeInformation.OSDescription,
                    architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    processorCount = Environment.ProcessorCount,
                    toolVersion,
                    findings = findingsPerSource * SourceCount,
                    rules = rulesPerSource * SourceCount,
                    findingsPerSource,
                    rulesPerSource,
                    repetition = index + 1,
                    rendererMilliseconds = samples[index].Milliseconds,
                    rendererAllocatedBytes = samples[index].AllocatedBytes,
                    outputUtf16Bytes,
                    liveManagedDeltaBytes,
                    outputSha256,
                    canonicalSha256,
                }));
            }
        }
    }

    private static Func<string> PrepareRender(ValidationOutcome outcome)
    {
        var renderer = new StructuredReportRenderer(new Infrastructure.CliRuntime());
        (string, ValidationOutcome)[] outcomes = [(Mode, outcome)];
        return () => renderer.Render("sarif", true, outcomes);
    }

    private static ValidationOutcome CreateScaleOutcome(int findingsPerSource, int rulesPerSource)
    {
        int[] indexes = Enumerable.Range(0, findingsPerSource).Reverse().ToArray();
        return CreateOutcome(
            indexes.Select(index => Native($"shared-{index % rulesPerSource:D4}", "native contract", $"Native.Type{index:D4}")).ToArray(),
            indexes.Select(index => Imported($"shared-{index % rulesPerSource:D4}", index)).ToArray(),
            indexes.Select(index => Annotation($"Annotation.Type{index:D4}", $"code-{index % rulesPerSource:D4}")).ToArray(),
            indexes.Select(index => Applicability($"Applicability.Control{index:D4}", $"applicability-{index % rulesPerSource:D4}")).ToArray());
    }

    private static ValidationOutcome CreateCollisionOutcome()
    {
        return CreateOutcome(
            [
                Native("external-evidence:Check", "native imported descriptor", "Native.Imported"),
                Native("canonical-annotation:existing", "native annotation descriptor", "Native.Annotation"),
                Native("Check", "native shared descriptor", "Native.Shared"),
            ],
            [Imported("check", 1), Imported("Check", 0)],
            [Annotation("Annotation.Z", "existing"), Annotation("Annotation.B", "New"), Annotation("Annotation.A", "New")],
            [Applicability("Applicability.C", "check"), Applicability("Applicability.B", "canonical-annotation:New"),
                Applicability("Applicability.A", "Check")]);
    }

    private static ValidationOutcome CreateAnnotationOnlyOutcome()
    {
        ValidationOutcome outcome = new(false,
            [Native("z-native", "native z descriptor", "Native.Z"), Native("a-native", "native a descriptor", "Native.A")],
            [], [], "off", [], "off", [], "off", [], [], [])
        {
            CanonicalAnnotationDiagnostics = [Annotation("Annotation.Z", "Z"), Annotation("Annotation.A", "A")],
        };

        return outcome.WithImportedDiagnostics(ArchitectureImportedDiagnosticProjector.Project(
            new SarifExternalDiagnosticSelectionResult([Imported("Middle", 0)])));
    }

    private static ValidationOutcome CreateOutcome(
        ArchitectureViolation[] native,
        SarifSelectedExternalDiagnostic[] imported,
        ArchitectureCanonicalAnnotationDiagnostic[] annotations,
        ArchitectureApplicabilityReason[] applicability)
    {
        ArchitectureApplicabilityExpectedEntry[] expected = applicability.Select(reason =>
            new ArchitectureApplicabilityExpectedEntry(reason.Provenance.ControlIdentity, reason.Provenance.Family,
                ArchitectureApplicabilityMembership.Required, reason.Provenance)).ToArray();
        ArchitectureApplicabilityRecord[] records = applicability.Select(reason =>
            new ArchitectureApplicabilityRecord(reason.Provenance.ControlIdentity, reason.Provenance.Family,
                ArchitectureApplicabilityRecordState.Unassessable, [reason], reason.Provenance)).ToArray();
        ArchitectureAssessmentCompletionEvidence? completion =
            ArchitectureApplicabilityEvaluator.Evaluate(expected, records, conformancePassed: false);

        return new ValidationOutcome(false, native, [], [], "off", [], "off", [], "off", [], [], [])
        {
            CanonicalAnnotationDiagnostics = annotations,
            ApplicabilityProjection = ArchitectureApplicabilityProjector.Project(completion, Mode),
        }.WithImportedDiagnostics(ArchitectureImportedDiagnosticProjector.Project(
            new SarifExternalDiagnosticSelectionResult(imported)));
    }

    private static ArchitectureViolation Native(string ruleId, string name, string subject)
    {
        return new ArchitectureViolation(name, ruleId, subject, "Forbidden", ["Forbidden.Type"]);
    }

    private static ArchitectureCanonicalAnnotationDiagnostic Annotation(string subject, string code)
    {
        return ArchitectureCanonicalAnnotationDiagnostic.Create(subject, code, "Example diagnostic.", "Example.AnnotationAttribute");
    }

    private static ArchitectureApplicabilityReason Applicability(string control, string ruleId)
    {
        return new ArchitectureApplicabilityReason(ArchitectureApplicabilityReasonCodes.UnmappedSubject, "topology", control, ruleId);
    }

    private static SarifSelectedExternalDiagnostic Imported(string ruleId, int index)
    {
        return new SarifSelectedExternalDiagnostic(
            $"external-diagnostic:v2:fixture-{index:D4}",
            new SarifEvidenceSourceDiagnostic(
                $"Imported finding {index:D4}", "EXT001", SarifEvidenceSourceSeverity.Warning,
                new SarifEvidenceSourceLocation($"src/Imported/{index:D4}.cs", new SarifEvidenceSourceRegion(startLine: 10))),
            SarifExternalDiagnosticGovernanceMode.Audit,
            new SarifExternalDiagnosticFingerprint(SarifExternalDiagnosticFingerprintOrigin.Source, $"fixture-{index:D4}", "primary"),
            [
                new SarifEvidenceProvenance(ruleId, "artifacts/fixture.sarif", ArtifactHash, "Example Analyzer", "1.2.3",
                    "fixture-run", 1, new SarifEvidenceResolvedContext(ruleId, "fixture-repo", "fixture-revision", "fixture-scope")),
            ]);
    }

    private static JsonElement.ArrayEnumerator Rules(JsonElement run)
    {
        return run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray();
    }

    private static string[] RuleIds(JsonElement run)
    {
        return Rules(run).Select(rule => rule.GetProperty("id").GetString()!).ToArray();
    }

    private static JsonElement[] Results(JsonElement run)
    {
        return run.GetProperty("results").EnumerateArray().ToArray();
    }

    private static JsonElement FindingProperties(JsonElement result)
    {
        return result.GetProperty("properties").GetProperty("arch_linter_net");
    }

    private static string Sha256(string value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    // Repair only the value of an existing index when hashing. A change to index presence,
    // rule order, result order, or the rest of the payload remains visible in the digest.
    private static string CanonicalOutputSha256(string sarif)
    {
        var document = JsonNode.Parse(sarif)!;
        JsonNode run = document["runs"]![0]!;
        var ruleIndexes = run["tool"]!["driver"]!["rules"]!.AsArray()
            .Select((rule, index) => (Id: rule!["id"]!.GetValue<string>(), Index: index))
            .ToDictionary(rule => rule.Id, rule => rule.Index, StringComparer.Ordinal);
        foreach (JsonObject result in run["results"]!.AsArray().OfType<JsonObject>())
        {
            if (result.ContainsKey("ruleIndex"))
            {
                result["ruleIndex"] = ruleIndexes[result["ruleId"]!.GetValue<string>()];
            }
        }

        return Sha256(document.ToJsonString());
    }

    // Sample heap liveness separately so forced collections do not enter timed calls.
    private static long MeasureRetainedManagedDelta(Func<string> render)
    {
        long before = GC.GetTotalMemory(forceFullCollection: true);
        string output = render();
        long after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(output);
        return after - before;
    }
}
