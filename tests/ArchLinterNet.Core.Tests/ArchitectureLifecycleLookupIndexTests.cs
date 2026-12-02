using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
public sealed class ArchitectureLifecycleLookupIndexTests
{
    [TestCase(1, 1)]
    [TestCase(8, 1)]
    [TestCase(64, 1)]
    [TestCase(1, 8)]
    [TestCase(1, 64)]
    public void WaiverLifecycle_IndexesUnmatchedRowsAndUsesOneLookupPerAlias(int waiverCount, int unmatchedCount)
    {
        ArchitectureContractDocument document = CreateWaiverDocument(waiverCount);
        ArchitectureUnmatchedIgnoredViolation[] unmatched = Enumerable.Range(0, unmatchedCount)
            .Select(index => new ArchitectureUnmatchedIgnoredViolation(
                $"unmatched-{index}", $"unmatched-{index}", index, "Source", "Target", "reason")
            {
                ContractGroup = "strict",
            })
            .ToArray();
        ArchitectureBaselineLookupWork work = new();

        IReadOnlyList<ArchitectureWaiverLifecycleRecord> records = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            document, "strict", unmatched, new DateOnly(2026, 12, 1), work: work);

        Assert.Multiple(() =>
        {
            Assert.That(records, Has.Count.EqualTo(waiverCount));
            Assert.That(work.UnmatchedRowsVisited, Is.EqualTo(unmatchedCount));
            Assert.That(work.UnmatchedRowsIndexed, Is.Zero);
            Assert.That(work.WaiverOccurrenceLookups, Is.EqualTo(waiverCount));
            Assert.That(work.UnmatchedRowsScanned, Is.Zero);
        });
    }

    [Test]
    public void WaiverLifecycle_PreservesAliasStaleRuleAndOrdinalStringEquality()
    {
        ArchitectureIgnoredViolation shared = new()
        {
            WaiverId = "ARCH-IGN-ALIAS",
            SourceType = "Source",
            ForbiddenReference = "Target",
            Reason = "reason",
        };
        ArchitectureContractDocument document = new()
        {
            Version = 2,
            Contracts = new ArchitectureContractGroups
            {
                Strict =
                [
                    new ArchitectureDependencyContract { Id = "Alias-A", Name = "alias", Source = "Source", IgnoredViolations = [shared] },
                    new ArchitectureDependencyContract { Id = "Alias-B", Name = "alias", Source = "Source", IgnoredViolations = [shared] },
                ],
            },
        };

        ArchitectureUnmatchedIgnoredViolation unmatched = new("alias", "Alias-A", 0, "Source", "Target", "reason")
        {
            ContractGroup = "strict",
        };
        ArchitectureWaiverLifecycleRecord record = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            document, "strict", [unmatched], new DateOnly(2026, 12, 1)).Single();
        ArchitectureUnmatchedIgnoredViolation unmatchedSecondAlias = new(
            "alias", "Alias-B", 0, "Source", "Target", "reason")
        {
            ContractGroup = "strict",
        };
        ArchitectureWaiverLifecycleRecord allAliasesUnmatched = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            document, "strict", [unmatched, unmatchedSecondAlias], new DateOnly(2026, 12, 1)).Single();
        ArchitectureUnmatchedIgnoredViolation wrongCase = new("ALIAS", "Alias-A", 0, "Source", "Target", "reason")
        {
            ContractGroup = "strict",
        };
        ArchitectureWaiverLifecycleRecord caseSensitiveMismatch = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            document, "strict", [wrongCase], new DateOnly(2026, 12, 1)).Single();

        // One selected alias still matches, so the authored declaration is active. A case-only
        // contract-name change does not match because the lifecycle key is ordinal.
        Assert.Multiple(() =>
        {
            Assert.That(record.State, Is.EqualTo("active"));
            Assert.That(record.MatchesGovernedFinding, Is.True);
            Assert.That(allAliasesUnmatched.State, Is.EqualTo("stale"));
            Assert.That(caseSensitiveMismatch.State, Is.EqualTo("active"));
        });
    }

    [TestCase(1, 1)]
    [TestCase(8, 1)]
    [TestCase(64, 1)]
    [TestCase(1, 8)]
    [TestCase(1, 64)]
    public void ApplicabilityProjection_IndexesOwnersAndFindings(int ownerCount, int findingCount)
    {
        ArchitectureContractDocument document = CreateApplicabilityDocument(ownerCount);
        IReadOnlyList<ArchitectureFinding> findings = CreateApplicabilityFindings(ownerCount, findingCount);
        ArchitectureBaselineLookupWork work = new();

        IReadOnlyList<ArchitectureBaselineCandidate> candidates = ArchitectureApplicabilityBaselineCandidateProjector
            .Project(document, "strict", findings, work);

        Assert.Multiple(() =>
        {
            Assert.That(candidates, Has.Count.EqualTo(findingCount));
            Assert.That(work.OwnerDescriptorsIndexed, Is.EqualTo(ownerCount));
            Assert.That(work.OwnerLookups, Is.EqualTo(findingCount));
            Assert.That(work.OwnerDescriptorsScanned, Is.Zero);
        });
    }

    [Test]
    public void ApplicabilityProjection_PreservesFamilyOrdinalAndContractIdIgnoreCaseRules()
    {
        ArchitectureContractDocument document = CreateApplicabilityDocument(1);
        ArchitectureFinding matching = CreateApplicabilityFinding("OWNER-0", "layout_convention_applicability");
        ArchitectureFinding wrongFamily = CreateApplicabilityFinding("owner-0", "Layout_Convention_Applicability");

        IReadOnlyList<ArchitectureBaselineCandidate> candidates = ArchitectureApplicabilityBaselineCandidateProjector
            .Project(document, "strict", [matching, wrongFamily]);

        Assert.That(candidates, Has.Count.EqualTo(1));
        Assert.That(candidates[0].ContractId, Is.EqualTo("OWNER-0"));
    }

    private static ArchitectureContractDocument CreateWaiverDocument(int count)
    {
        return new ArchitectureContractDocument
        {
            Version = 2,
            Contracts = new ArchitectureContractGroups
            {
                Strict = Enumerable.Range(0, count)
                    .Select(index => new ArchitectureDependencyContract
                    {
                        Id = $"waiver-{index}",
                        Name = $"waiver-{index}",
                        Source = "Source",
                        IgnoredViolations =
                        [
                            new ArchitectureIgnoredViolation
                            {
                                WaiverId = $"ARCH-IGN-{index}",
                                SourceType = "Source",
                                ForbiddenReference = "Target",
                                Reason = "reason",
                                Target = new ArchitectureWaiverTarget { Fingerprint = "sha256:" + new string('a', 64) },
                            },
                        ],
                    })
                    .ToList(),
            },
        };
    }

    private static ArchitectureContractDocument CreateApplicabilityDocument(int count)
    {
        return new ArchitectureContractDocument
        {
            Version = 1,
            Contracts = new ArchitectureContractGroups
            {
                StrictLayoutConventionApplicability = Enumerable.Range(0, count)
                    .Select(index => new ArchitectureLayoutConventionApplicabilityContract
                    {
                        Id = $"owner-{index}",
                        Name = $"owner-{index}",
                        Scope = ".",
                    })
                    .ToList(),
            },
        };
    }

    private static IReadOnlyList<ArchitectureFinding> CreateApplicabilityFindings(int ownerCount, int findingCount) =>
        Enumerable.Range(0, findingCount)
            .Select(index => CreateApplicabilityFinding(
                $"owner-{ownerCount - 1}", "layout_convention_applicability", $"control-{index}"))
            .ToArray();

    private static ArchitectureFinding CreateApplicabilityFinding(
        string contractId,
        string family,
        string controlIdentity = "control")
    {
        var provenance = new ArchitectureApplicabilityProvenance(family, controlIdentity, contractId);
        var reason = new ArchitectureApplicabilityReason(
            ArchitectureApplicabilityReasonCodes.MissingRequiredInput, provenance);
        var diagnostic = new ArchitectureApplicabilityDiagnostic(
            "owner",
            contractId,
            controlIdentity,
            family,
            ArchitectureApplicabilityMembership.Required,
            ArchitectureApplicabilityRecordState.Unassessable,
            ArchitectureApplicabilityRecordState.Unassessable,
            reason,
            provenance);
        return ArchitectureFindingMapper.FromApplicabilityDiagnostic(diagnostic, "strict");
    }
}
