using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

public sealed partial class ArchitectureBaselineLookupPerformanceEvidenceTests
{
    [Test]
    public void IndexedLookupScales_PreserveBaselineReportsAndBoundWork()
    {
        foreach ((int baselineCount, string digest) in new[]
        {
            (32, "72a0df70cffdc3028e702b0fdc160b449a6064614bb530e1bfe4005e28b028d4"),
            (128, "2cbd17a9ee4d3177d5bfbb64d86a52e1372fcf7100e6fba5600823658519be9b"),
            (512, "e10550c27469bb3009b4d3d67522edc807f2e04f242f294410f300e0c3fff150"),
        })
        {
            AssertComparisonWork(baselineCount, 128, digest);
            AssertMigrationWork(baselineCount, 128,
                baselineCount switch
                {
                    32 => "fc25b642b3df150dcdd87c465854532c3903b9b78159d3cb031c10758f22dfbe",
                    128 => "31e3fec95da3c994ee9dd6bc52c7dd1e1dbb564999b35b0988076d896a1bd589",
                    _ => "158ff4a89dc80c9268d2af368231a13e2311f1924f9ef995d13b25530fd05383",
                });
        }

        foreach ((int candidateCount, string migrateDigest) in new[]
        {
            (64, "a5a4d7c4b4849162bf02ec4d31f888fc0d504db68a9841c189c3bcf522ff27d0"),
            (256, "76ba4eee5df9413ed741916cce7e60eb958ffbfdb966cafac37d9318d0a43525"),
            (1_024, "4fd1d135a1cdca69907089640611aacb60a8ecf7a58e0df4e24ff31b3494a952"),
        })
        {
            AssertComparisonWork(16, candidateCount,
                "16bac7595591f26f12e5c499d085de6e98b2726e0e0f9ed50361b11eeb3241ff");
            AssertMigrationWork(16, candidateCount, migrateDigest);
        }

        AssertWaiverWork(32, 128, "6f667b0c65033532f176216046528af7ed901a578a7c0069d4961f1ba9d624ca");
        AssertWaiverWork(128, 128, "3c1002d12f9efe7cf4786b6c1925b1da0cc8723e55521007f28c9153bea4263d");
        AssertWaiverWork(512, 128, "ed692050e56a3e98fb6d75ac071c1446d94acb6adc3eb4aadf97c7250f826948");
        foreach (int unmatchedCount in new[] { 64, 256, 1_024 })
        {
            AssertWaiverWork(16, unmatchedCount,
                "afc7ff3c2f3d08ef38dc45d9d544daea4a2171f989e85c13186bcbf6e1a09eff");
        }

        AssertApplicabilityWork(32, 128, "5582ffceaea16f57857b9162eebcadeec45e7da0a985ed0117498e17524864c3");
        AssertApplicabilityWork(128, 128, "32d8ce88d12112b2240537eec43d0b3b628172045c1743d963e35b53495c9845");
        AssertApplicabilityWork(512, 128, "948f7606b08bc4e2d9b8322df09be8bc8e2fa52214100691c5a4669554b39e28");
        AssertApplicabilityWork(16, 64, "684aacab94903b3c4a3ef74483b9c823fb8899790ce3def16529deee818dc9ce");
        AssertApplicabilityWork(16, 256, "06ffe102571252712e90cdaa455d9726c850bf4d904edda3973e4ea49a4c97bd");
        AssertApplicabilityWork(16, 1_024, "90bd46c0c992a907c8b64e797aaf9364fa22fbf336a43a2571d776d7ed29356c");
    }

    private static void AssertComparisonWork(int baselineCount, int candidateCount, string expectedDigest)
    {
        ArchitectureBaselineLookupWork work = new();
        ArchitectureBaselineComparisonResult result = ArchitectureBaselineComparer.CompareWithWork(
            CreatePolicy(), CreateBaseline(3, baselineCount), CreateCandidates(candidateCount, structured: true), "all", work);

        Assert.Multiple(() =>
        {
            Assert.That(ComparisonDigest(result), Is.EqualTo(expectedDigest));
            Assert.That(result.Ambiguous, Has.Count.EqualTo(baselineCount));
            Assert.That(work.CandidateRowsIndexed, Is.EqualTo(candidateCount));
            Assert.That(work.CandidateLookups, Is.EqualTo(baselineCount));
            Assert.That(work.CandidateMatchesReturned, Is.EqualTo((long)baselineCount * candidateCount));
            Assert.That(work.NewCandidateRowsVisited, Is.EqualTo(candidateCount));
        });
    }

    private static void AssertMigrationWork(int baselineCount, int candidateCount, string expectedDigest)
    {
        ArchitectureBaselineDocument baseline = CreateBaseline(1, baselineCount);
        IReadOnlyList<ArchitectureBaselineCandidate> candidates = CreateCandidates(candidateCount, structured: false);
        Scenario scenario = new(CreatePolicy(), baseline, candidates);
        ArchitectureBaselineApplicationService service = CreateApplicationService(
            baseline,
            candidates,
            useRealGenerator: true);
        var request = new BaselineMigrateRequest
        {
            PolicyPath = "synthetic.arch.yml",
            BaselinePath = "synthetic.baseline.yml",
            DryRun = true,
        };
        ArchitectureBaselineLookupWork work = new();
        BaselineMigrateOutcome result = service.MigrateWithWork(request, work);
        BaselineMigrateOutcome legacyReference = MigrateWithLegacyCandidateScans(scenario);

        Assert.Multiple(() =>
        {
            Assert.That(MigrationReportDigest(result), Is.EqualTo(expectedDigest));
            Assert.That(MigrationDigest(result), Is.EqualTo(MigrationDigest(legacyReference)));
            Assert.That(result.AmbiguousCount, Is.EqualTo(baselineCount));
            Assert.That(result.Report, Has.Count.EqualTo(baselineCount));
            Assert.That(result.Report.Select(entry => entry.MatchCount), Is.All.EqualTo(candidateCount));
            Assert.That(work.CandidateRowsIndexed, Is.EqualTo(candidateCount));
            Assert.That(work.CandidateLookups, Is.EqualTo(baselineCount));
            Assert.That(work.CandidateMatchesReturned, Is.EqualTo((long)baselineCount * candidateCount));
        });
    }

    private static string MigrationReportDigest(BaselineMigrateOutcome outcome)
    {
        return Digest(new
        {
            outcome.Succeeded,
            outcome.MatchedCount,
            outcome.StaleCount,
            outcome.AmbiguousCount,
            outcome.Report,
        });
    }

    private static void AssertWaiverWork(int waiverCount, int unmatchedCount, string expectedDigest)
    {
        ArchitectureContractDocument policy = CreateWaiverPolicy(waiverCount);
        IReadOnlyList<ArchitectureUnmatchedIgnoredViolation> unmatched = CreateUnmatched(unmatchedCount);
        ArchitectureBaselineLookupWork work = new();
        IReadOnlyList<ArchitectureWaiverLifecycleRecord> records = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            policy, "strict", unmatched, new DateOnly(2026, 12, 1), work: work);

        Assert.Multiple(() =>
        {
            Assert.That(Digest(records), Is.EqualTo(expectedDigest));
            Assert.That(records, Has.Count.EqualTo(waiverCount));
            Assert.That(records.Select(record => record.State), Is.All.EqualTo("active"));
            Assert.That(work.UnmatchedRowsVisited, Is.EqualTo(unmatchedCount));
            Assert.That(work.UnmatchedRowsIndexed, Is.Zero);
            Assert.That(work.WaiverOccurrenceLookups, Is.EqualTo(waiverCount));
        });
    }

    private static void AssertApplicabilityWork(int ownerCount, int findingCount, string expectedDigest)
    {
        ArchitectureContractDocument policy = CreateApplicabilityPolicy(ownerCount);
        IReadOnlyList<ArchitectureFinding> findings = CreateApplicabilityFindings(ownerCount, findingCount);
        ArchitectureBaselineLookupWork work = new();
        IReadOnlyList<ArchitectureBaselineCandidate> candidates = ArchitectureApplicabilityBaselineCandidateProjector.Project(
            policy, "strict", findings, work);

        Assert.Multiple(() =>
        {
            Assert.That(Digest(candidates), Is.EqualTo(expectedDigest));
            Assert.That(candidates, Has.Count.EqualTo(findingCount));
            Assert.That(work.OwnerDescriptorsIndexed, Is.EqualTo(ownerCount));
            Assert.That(work.OwnerLookups, Is.EqualTo(findingCount));
        });
    }
}
