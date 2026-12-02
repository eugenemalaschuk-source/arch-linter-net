using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;

namespace ArchLinterNet.Core.Tests;

public sealed partial class ArchitectureBaselineLookupPerformanceEvidenceTests
{
    private static Scenario CreateUniqueScenario(int version, int baselineCount, int candidateCount, bool structured)
    {
        IReadOnlyList<ArchitectureBaselineCandidate> candidates = CreateUniqueCandidates(candidateCount, structured);
        ArchitectureBaselineDocument baseline = CreateBaselineFromRows(version, candidates.Take(baselineCount).ToArray());
        return new Scenario(CreatePolicy(), baseline, candidates);
    }

    private static Scenario CreateMixedCardinalityScenario(int version, bool structured)
    {
        const int bucketCount = 160;
        const int ambiguousMultiplicity = 4;
        List<ArchitectureBaselineCandidate> baselineRows = [];
        List<ArchitectureBaselineCandidate> candidates = [];

        IReadOnlyList<ArchitectureBaselineCandidate> staleRows = CreateUniqueCandidates(bucketCount, structured, occurrenceOffset: 1_000);
        baselineRows.AddRange(staleRows);

        IReadOnlyList<ArchitectureBaselineCandidate> matchedRows = CreateUniqueCandidates(bucketCount, structured, occurrenceOffset: 10_000);
        baselineRows.AddRange(matchedRows);
        candidates.AddRange(matchedRows);

        IReadOnlyList<ArchitectureBaselineCandidate> ambiguousRows = CreateUniqueCandidates(bucketCount, structured, occurrenceOffset: 20_000);
        baselineRows.AddRange(ambiguousRows);
        foreach (ArchitectureBaselineCandidate row in ambiguousRows)
        {
            for (int copy = 0; copy < ambiguousMultiplicity; copy++)
            {
                candidates.Add(row);
            }
        }

        return new Scenario(CreatePolicy(), CreateBaselineFromRows(version, baselineRows), candidates);
    }

    private static IReadOnlyList<ArchitectureBaselineCandidate> CreateUniqueCandidates(
        int count,
        bool structured,
        int occurrenceOffset = 0)
    {
        return Enumerable.Range(0, count)
            .Select(index => new ArchitectureBaselineCandidate(
                "strict",
                "synthetic-rule",
                $"Synthetic.SourceType.{index + occurrenceOffset:D6}",
                $"Synthetic.Target.{index + occurrenceOffset:D6}",
                structured ? CreateUniqueIdentity(sourceType: $"Synthetic.SourceType.{index + occurrenceOffset:D6}", targetMember: $"Synthetic.Target.{index + occurrenceOffset:D6}", occurrence: index + occurrenceOffset) : null))
            .ToArray();
    }

    private static ArchitectureViolationIdentity CreateUniqueIdentity(string sourceType, string targetMember, int occurrence)
    {
        return new ArchitectureViolationIdentity(
            ArchitectureViolationIdentity.CurrentVersion,
            "strict",
            "dependency",
            "synthetic-rule",
            null,
            sourceType,
            null,
            null,
            null,
            targetMember,
            occurrence);
    }

    private static ArchitectureBaselineDocument CreateBaselineFromRows(
        int version,
        IReadOnlyList<ArchitectureBaselineCandidate> rows)
    {
        List<ArchitectureBaselineContractEntry> groups = [];
        foreach (IGrouping<string, ArchitectureBaselineCandidate> group in rows.GroupBy(candidate => candidate.ContractGroup, StringComparer.Ordinal))
        {
            foreach (IGrouping<string, ArchitectureBaselineCandidate> contract in group.GroupBy(candidate => candidate.ContractId!, StringComparer.Ordinal))
            {
                var entry = new ArchitectureBaselineContractEntry { Id = contract.Key };
                foreach (ArchitectureBaselineCandidate candidate in contract)
                {
                    entry.IgnoredViolations.Add(version == 1
                        ? new ArchitectureBaselineIgnoredViolation
                        {
                            SourceType = candidate.SourceType,
                            ForbiddenReference = candidate.ForbiddenReference,
                            Reason = "synthetic baseline",
                        }
                        : ArchitectureBaselineIgnoredViolation.FromIdentity(
                            candidate.Identity!, candidate.SourceType, candidate.ForbiddenReference, "synthetic baseline"));
                }

                groups.Add(entry);
            }
        }

        ArchitectureBaselineContractGroups baselineGroups = new();
        foreach (string groupName in rows.Select(candidate => candidate.ContractGroup).Distinct(StringComparer.Ordinal))
        {
            baselineGroups.SetGroup(groupName, groups.Where(entry => rows.Any(candidate => candidate.ContractGroup == groupName && candidate.ContractId == entry.Id)).ToList());
        }

        return new ArchitectureBaselineDocument { Version = version, Baseline = baselineGroups };
    }

    private static BaselineMigrateOutcome MigrateWithLegacyCandidateScans(Scenario scenario)
    {
        List<BaselineMigrateEntryReport> reports = [];
        List<ArchitectureBaselineComparisonEntry> migratedEntries = [];
        int matched = 0;
        int stale = 0;
        int ambiguous = 0;

        foreach (string groupName in ArchitectureBaselineContractGroups.GroupNames)
        {
            foreach (ArchitectureBaselineContractEntry entry in scenario.Baseline.Baseline.GetGroup(groupName))
            {
                foreach (ArchitectureBaselineIgnoredViolation ignore in entry.IgnoredViolations)
                {
                    ArchitectureBaselineCandidate[] matches = scenario.Candidates
                        .Where(candidate => candidate.ContractGroup == groupName
                            && string.Equals(candidate.ContractId, entry.Id, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(candidate.SourceType, ignore.SourceType, StringComparison.Ordinal)
                            && string.Equals(candidate.ForbiddenReference, ignore.ForbiddenReference, StringComparison.Ordinal))
                        .ToArray();
                    if (matches.Length == 1)
                    {
                        ArchitectureBaselineCandidate candidate = matches[0];
                        matched++;
                        migratedEntries.Add(new ArchitectureBaselineComparisonEntry(
                            groupName, entry.Id, candidate.SourceType, candidate.ForbiddenReference, ignore.Reason, candidate.Identity)
                        {
                            Issue = ignore.Issue,
                        });
                        reports.Add(new BaselineMigrateEntryReport(
                            groupName, entry.Id, ignore.SourceType, ignore.ForbiddenReference, "matched", 1)
                        {
                            Identity = candidate.Identity,
                        });
                    }
                    else if (matches.Length == 0)
                    {
                        stale++;
                        reports.Add(new BaselineMigrateEntryReport(
                            groupName, entry.Id, ignore.SourceType, ignore.ForbiddenReference, "stale", 0));
                    }
                    else
                    {
                        ambiguous++;
                        reports.Add(new BaselineMigrateEntryReport(
                            groupName, entry.Id, ignore.SourceType, ignore.ForbiddenReference, "ambiguous", matches.Length));
                    }
                }
            }
        }

        ArchitectureBaselineGenerator generator = new();
        ArchitectureBaselineDocument document = generator.BuildFromEntries(
            migratedEntries, ArchitectureViolationIdentity.CurrentVersion);
        return new BaselineMigrateOutcome(
            ambiguous == 0,
            generator.Serialize(document),
            matched,
            stale,
            ambiguous,
            reports,
            Array.Empty<ArchitectureViolation>());
    }

    private static ScopedScenario CreateScopedScenario()
    {
        string[] strictIds = ["strict-rule-0", "strict-rule-1", "strict-rule-2"];
        string[] auditIds = ["audit-rule-0", "audit-rule-1", "audit-rule-2"];
        ArchitectureContractDocument policy = new()
        {
            Version = 1,
            Contracts = new ArchitectureContractGroups
            {
                Strict = strictIds.Select(id => new ArchitectureDependencyContract { Id = id, Name = id, Source = "Synthetic.Source" }).ToList(),
                Audit = auditIds.Select(id => new ArchitectureDependencyContract { Id = id, Name = id, Source = "Synthetic.Source" }).ToList(),
            },
        };

        List<ArchitectureBaselineCandidate> candidates = [];
        List<ArchitectureBaselineContractEntry> strictEntries = [];
        List<ArchitectureBaselineContractEntry> auditEntries = [];
        AddGroup("strict", strictIds, strictEntries, candidates);
        AddGroup("audit", auditIds, auditEntries, candidates);
        ArchitectureBaselineDocument baseline = new()
        {
            Version = 3,
            Baseline = new ArchitectureBaselineContractGroups { Strict = strictEntries, Audit = auditEntries },
        };
        return new ScopedScenario(policy, baseline, candidates, ["strict-rule-0", "audit-rule-2"]);

        static void AddGroup(
            string groupName,
            IReadOnlyList<string> contractIds,
            List<ArchitectureBaselineContractEntry> entries,
            List<ArchitectureBaselineCandidate> allCandidates)
        {
            foreach (string contractId in contractIds)
            {
                var entry = new ArchitectureBaselineContractEntry { Id = contractId };
                for (int index = 0; index < 128; index++)
                {
                    string source = $"Synthetic.{groupName}.{contractId}.Source.{index:D3}";
                    string target = $"Synthetic.{groupName}.{contractId}.Target.{index:D3}";
                    ArchitectureViolationIdentity identity = CreateScopedIdentity(groupName, contractId, source, target, index);
                    allCandidates.Add(new ArchitectureBaselineCandidate(groupName, contractId, source, target, identity));
                    entry.IgnoredViolations.Add(ArchitectureBaselineIgnoredViolation.FromIdentity(
                        identity, source, target, "synthetic baseline"));
                }

                entries.Add(entry);
            }
        }
    }

    private static ArchitectureViolationIdentity CreateScopedIdentity(
        string groupName,
        string contractId,
        string sourceType,
        string forbiddenReference,
        int occurrence)
    {
        return new ArchitectureViolationIdentity(
            ArchitectureViolationIdentity.CurrentVersion,
            groupName,
            "dependency",
            contractId,
            null,
            sourceType,
            null,
            null,
            null,
            forbiddenReference,
            occurrence);
    }

    private static IReadOnlyList<ArchitectureUnmatchedIgnoredViolation> CreateMatchingUnmatchedOccurrences(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index => new ArchitectureUnmatchedIgnoredViolation(
                $"waiver-contract-{index:D6}",
                $"waiver-contract-{index:D6}",
                0,
                "Synthetic.SourceType",
                "Synthetic.Target",
                "synthetic")
            {
                ContractGroup = "strict",
            })
            .ToArray();
    }

    private sealed record Scenario(
        ArchitectureContractDocument Policy,
        ArchitectureBaselineDocument Baseline,
        IReadOnlyList<ArchitectureBaselineCandidate> Candidates);

    private sealed record ScopedScenario(
        ArchitectureContractDocument Policy,
        ArchitectureBaselineDocument Baseline,
        IReadOnlyList<ArchitectureBaselineCandidate> Candidates,
        IReadOnlyCollection<string> SelectedContractIds);
}
