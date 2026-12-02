using System.Runtime.InteropServices;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

public sealed partial class ArchitectureBaselineLookupPerformanceEvidenceTests
{
    [Test]
    public void RealisticLookupShapes_PreserveMixedAndScopedOutcomes()
    {
        Scenario unique = CreateUniqueScenario(version: 3, baselineCount: 512, candidateCount: 1_024, structured: true);
        ArchitectureBaselineLookupWork uniqueWork = new();
        ArchitectureBaselineComparisonResult uniqueResult = ArchitectureBaselineComparer.CompareWithWork(
            unique.Policy, unique.Baseline, unique.Candidates, "all", uniqueWork);

        Assert.Multiple(() =>
        {
            Assert.That(uniqueResult.Frozen, Has.Count.EqualTo(512));
            Assert.That(uniqueResult.New, Has.Count.EqualTo(512));
            Assert.That(uniqueWork.CandidateRowsIndexed, Is.EqualTo(1_024));
            Assert.That(uniqueWork.CandidateLookups, Is.EqualTo(512));
            Assert.That(uniqueWork.CandidateMatchesReturned, Is.EqualTo(512));
        });

        Scenario mixed = CreateMixedCardinalityScenario(version: 3, structured: true);
        ArchitectureBaselineLookupWork mixedWork = new();
        ArchitectureBaselineComparisonResult mixedResult = ArchitectureBaselineComparer.CompareWithWork(
            mixed.Policy, mixed.Baseline, mixed.Candidates, "all", mixedWork);

        Assert.Multiple(() =>
        {
            Assert.That(mixedResult.Resolved, Has.Count.EqualTo(160));
            Assert.That(mixedResult.Frozen, Has.Count.EqualTo(160));
            Assert.That(mixedResult.Ambiguous, Has.Count.EqualTo(160));
            Assert.That(mixedWork.CandidateMatchesReturned, Is.EqualTo(800));
        });

        Scenario migration = CreateMixedCardinalityScenario(version: 1, structured: false);
        ArchitectureBaselineApplicationService migrationService = CreateApplicationService(
            migration.Baseline,
            migration.Candidates,
            useRealGenerator: true);
        var migrateRequest = new BaselineMigrateRequest
        {
            PolicyPath = "synthetic.arch.yml",
            BaselinePath = "synthetic.baseline.yml",
            DryRun = true,
        };
        BaselineMigrateOutcome migrated = migrationService.Migrate(migrateRequest);
        BaselineMigrateOutcome legacyReference = MigrateWithLegacyCandidateScans(migration);
        Assert.That(MigrationDigest(migrated), Is.EqualTo(MigrationDigest(legacyReference)));
        Assert.Multiple(() =>
        {
            Assert.That(migrated.MatchedCount, Is.EqualTo(160));
            Assert.That(migrated.StaleCount, Is.EqualTo(160));
            Assert.That(migrated.AmbiguousCount, Is.EqualTo(160));
            Assert.That(migrated.Succeeded, Is.False);
            Assert.That(migrated.Yaml, Is.Not.Null.And.Not.Empty);
        });

        ArchitectureBaselineDocument emptyBaseline = CreateBaselineFromRows(3, Array.Empty<ArchitectureBaselineCandidate>());
        IReadOnlyList<ArchitectureBaselineCandidate> manyCandidates = CreateUniqueCandidates(1_024, structured: true);
        ArchitectureBaselineComparisonResult emptyResult = ArchitectureBaselineComparer.Compare(
            CreatePolicy(), emptyBaseline, manyCandidates, "all");
        Assert.That(emptyResult.New, Has.Count.EqualTo(1_024));

        ArchitectureBaselineDocument smallBaseline = CreateBaseline(1, 8);
        ArchitectureBaselineComparisonResult smallResult = ArchitectureBaselineComparer.Compare(
            CreatePolicy(), smallBaseline, CreateUniqueCandidates(1_024, structured: false), "all");
        Assert.That(smallResult.Resolved, Has.Count.EqualTo(8));

        ScopedScenario scoped = CreateScopedScenario();
        ArchitectureBaselineLookupWork scopedWork = new();
        ArchitectureBaselineComparisonResult scopedResult = ArchitectureBaselineComparer.CompareWithWork(
            scoped.Policy,
            scoped.Baseline,
            scoped.Candidates,
            "all",
            scopedWork,
            scoped.SelectedContractIds);

        Assert.Multiple(() =>
        {
            Assert.That(scopedResult.Frozen, Has.Count.EqualTo(256));
            Assert.That(scopedResult.OutOfScope, Has.Count.EqualTo(512));
            Assert.That(scopedWork.CandidateLookups, Is.EqualTo(256));
        });

        IReadOnlyList<ArchitectureWaiverLifecycleRecord> waiverRecords = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            CreateWaiverPolicy(512),
            "strict",
            CreateMatchingUnmatchedOccurrences(512),
            new DateOnly(2026, 12, 1));
        Assert.That(waiverRecords.Select(record => record.State), Is.All.EqualTo("stale"));
    }

    [Test]
    [Explicit("Hardware-sensitive #1128 representative workload timing; five samples per declared shape.")]
    public void RunBaselineLookupRealisticEffectMatrix()
    {
        string sourceRevision = Environment.GetEnvironmentVariable("ARCHLINTER_BASELINE_LOOKUP_SOURCE_REVISION")
            ?? "not supplied";
        string environment = $"{RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; "
            + $"{RuntimeInformation.ProcessArchitecture}; processors={Environment.ProcessorCount}";

        WriteComparisonScenario("unique-identities-b512-f1024", CreateUniqueScenario(3, 512, 1_024, structured: true), "all", null, sourceRevision, environment);
        WriteMigrationScenario("unique-identities-b512-f1024", CreateUniqueScenario(1, 512, 1_024, structured: false), sourceRevision, environment);
        WriteComparisonScenario("mixed-cardinality-0-1-n", CreateMixedCardinalityScenario(3, structured: true), "all", null, sourceRevision, environment);
        WriteMigrationScenario("mixed-cardinality-0-1-n", CreateMixedCardinalityScenario(1, structured: false), sourceRevision, environment);

        IReadOnlyList<ArchitectureBaselineCandidate> manyCandidates = CreateUniqueCandidates(1_024, structured: false);
        WriteComparisonScenario(
            "empty-baseline-f1024",
            new Scenario(CreatePolicy(), CreateBaselineFromRows(3, Array.Empty<ArchitectureBaselineCandidate>()), manyCandidates),
            "all",
            null,
            sourceRevision,
            environment);
        WriteMigrationScenario(
            "empty-baseline-f1024",
            new Scenario(CreatePolicy(), CreateBaselineFromRows(1, Array.Empty<ArchitectureBaselineCandidate>()), manyCandidates),
            sourceRevision,
            environment);

        WriteComparisonScenario(
            "small-baseline-b8-f1024",
            new Scenario(CreatePolicy(), CreateBaseline(3, 8), manyCandidates),
            "all",
            null,
            sourceRevision,
            environment);
        WriteMigrationScenario(
            "small-baseline-b8-f1024",
            new Scenario(CreatePolicy(), CreateBaseline(1, 8), manyCandidates),
            sourceRevision,
            environment);

        ScopedScenario scoped = CreateScopedScenario();
        WriteComparisonScenario(
            "scoped-groups-strict-audit",
            new Scenario(scoped.Policy, scoped.Baseline, scoped.Candidates),
            "all",
            scoped.SelectedContractIds,
            sourceRevision,
            environment);
        WriteMatchedWaiverScenario(512, sourceRevision, environment);
    }

    private static void WriteComparisonScenario(
        string shape,
        Scenario scenario,
        string mode,
        IReadOnlyCollection<string>? selectedContractIds,
        string sourceRevision,
        string environment)
    {
        ArchitectureBaselineLookupWork work = new();
        ArchitectureBaselineComparisonResult counted = ArchitectureBaselineComparer.CompareWithWork(
            scenario.Policy, scenario.Baseline, scenario.Candidates, mode, work, selectedContractIds);
        Measurement[] samples = Measure(
            () => ArchitectureBaselineComparer.Compare(scenario.Policy, scenario.Baseline, scenario.Candidates, mode, selectedContractIds),
            ComparisonDigest);

        WriteRow(new
        {
            Operation = "compare",
            Shape = shape,
            BaselineEntries = scenario.Baseline.Baseline.GetGroup("strict").Sum(entry => entry.IgnoredViolations.Count)
                + scenario.Baseline.Baseline.GetGroup("audit").Sum(entry => entry.IgnoredViolations.Count),
            Candidates = scenario.Candidates.Count,
            IndexedWork = new
            {
                work.CandidateRowsIndexed,
                work.CandidateLookups,
                work.CandidateMatchesReturned,
                work.NewCandidateRowsVisited,
            },
            CanonicalReportSha256 = ComparisonDigest(counted),
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
        });
    }

    private static void WriteMigrationScenario(string shape, Scenario scenario, string sourceRevision, string environment)
    {
        ArchitectureBaselineApplicationService service = CreateApplicationService(
            scenario.Baseline,
            scenario.Candidates,
            useRealGenerator: true);
        var request = new BaselineMigrateRequest
        {
            PolicyPath = "synthetic.arch.yml",
            BaselinePath = "synthetic.baseline.yml",
            DryRun = true,
        };
        ArchitectureBaselineLookupWork work = new();
        BaselineMigrateOutcome counted = service.MigrateWithWork(request, work);
        Measurement[] samples = Measure(() => service.Migrate(request), MigrationDigest);

        WriteRow(new
        {
            Operation = "migrate",
            Shape = shape,
            BaselineEntries = scenario.Baseline.Baseline.GetGroup("strict").Sum(entry => entry.IgnoredViolations.Count),
            Candidates = scenario.Candidates.Count,
            IndexedWork = new { work.CandidateRowsIndexed, work.CandidateLookups, work.CandidateMatchesReturned },
            CanonicalOutcomeSha256 = MigrationDigest(counted),
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
        });
    }

    private static void WriteMatchedWaiverScenario(int count, string sourceRevision, string environment)
    {
        ArchitectureContractDocument policy = CreateWaiverPolicy(count);
        IReadOnlyList<ArchitectureUnmatchedIgnoredViolation> unmatched = CreateMatchingUnmatchedOccurrences(count);
        ArchitectureBaselineLookupWork work = new();
        IReadOnlyList<ArchitectureWaiverLifecycleRecord> counted = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            policy, "strict", unmatched, new DateOnly(2026, 12, 1), work: work);
        Measurement[] samples = Measure(
            () => ArchitectureWaiverLifecycleEvaluator.Evaluate(policy, "strict", unmatched, new DateOnly(2026, 12, 1)),
            Digest);

        WriteRow(new
        {
            Operation = "waiver-lifecycle",
            Shape = "matching-occurrences-w512-u512",
            Waivers = count,
            UnmatchedOccurrences = count,
            IndexedWork = new { work.UnmatchedRowsVisited, work.UnmatchedRowsIndexed, work.WaiverOccurrenceLookups },
            CanonicalReportSha256 = Digest(counted),
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
        });
    }

}
