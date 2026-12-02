using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Abstractions;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Reporting;
using ArchLinterNet.Core.Validation;
using NUnit.Framework;
using ArchitectureContractGroups = ArchLinterNet.Core.Contracts.Families.ArchitectureContractGroups;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
[Category("Benchmark")]
public sealed partial class ArchitectureBaselineLookupPerformanceEvidenceTests
{
    private const int SampleCount = 5;

    [Test]
    [Explicit("Hardware-sensitive #1128 benchmark; run manually before and after the indexed lookups.")]
    public void RunBaselineLookupEffectMatrix()
    {
        string environment = $"{RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; "
            + $"{RuntimeInformation.ProcessArchitecture}; processors={Environment.ProcessorCount}";
        string sourceRevision = Environment.GetEnvironmentVariable("ARCHLINTER_BASELINE_LOOKUP_SOURCE_REVISION")
            ?? "not supplied";

        foreach (int baselineCount in new[] { 32, 128, 512 })
        {
            WriteComparison("B", baselineCount, 128, sourceRevision, environment);
            WriteMigration("B", baselineCount, 128, sourceRevision, environment);
        }

        foreach (int candidateCount in new[] { 64, 256, 1_024 })
        {
            WriteComparison("F", 16, candidateCount, sourceRevision, environment);
            WriteMigration("F", 16, candidateCount, sourceRevision, environment);
        }

        foreach (int waiverCount in new[] { 32, 128, 512 })
        {
            WriteWaivers("W", waiverCount, 128, sourceRevision, environment);
        }

        foreach (int unmatchedCount in new[] { 64, 256, 1_024 })
        {
            WriteWaivers("U", 16, unmatchedCount, sourceRevision, environment);
        }

        foreach (int ownerCount in new[] { 32, 128, 512 })
        {
            WriteApplicability("C", ownerCount, 128, sourceRevision, environment);
        }

        foreach (int findingCount in new[] { 64, 256, 1_024 })
        {
            WriteApplicability("F", 16, findingCount, sourceRevision, environment);
        }
    }

    private static void WriteComparison(
        string variedDimension, int baselineCount, int candidateCount, string sourceRevision, string environment)
    {
        ArchitectureContractDocument policy = CreatePolicy();
        ArchitectureBaselineDocument baseline = CreateBaseline(3, baselineCount);
        IReadOnlyList<ArchitectureBaselineCandidate> candidates = CreateCandidates(candidateCount, structured: true);
        ArchitectureBaselineLookupWork work = new();
        ArchitectureBaselineComparisonResult counted = ArchitectureBaselineComparer.CompareWithWork(
            policy, baseline, candidates, "all", work);
        string digest = ComparisonDigest(counted);
        Measurement[] samples = Measure(
            () => ArchitectureBaselineComparer.Compare(policy, baseline, candidates, "all"),
            ComparisonDigest);

        WriteRow(new
        {
            Operation = "compare-v3",
            VariedDimension = variedDimension,
            BaselineEntries = baselineCount,
            Candidates = candidateCount,
            IndexedWork = new
            {
                CandidateRowsIndexed = work.CandidateRowsIndexed,
                CandidateLookups = work.CandidateLookups,
                CandidateMatchesReturned = work.CandidateMatchesReturned,
                NewCandidateRowsVisited = work.NewCandidateRowsVisited,
            },
            CanonicalReportSha256 = digest,
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
            PhaseShare = "not measured: no isolated baseline-compare phase is exposed",
            RetainedMemory = "not measured",
            PeakProcessMemory = "not measured",
        });
    }

    private static void WriteMigration(
        string variedDimension, int baselineCount, int candidateCount, string sourceRevision, string environment)
    {
        ArchitectureBaselineDocument baseline = CreateBaseline(1, baselineCount);
        IReadOnlyList<ArchitectureBaselineCandidate> candidates = CreateCandidates(candidateCount, structured: false);
        ArchitectureBaselineApplicationService service = CreateApplicationService(baseline, candidates);
        var request = new BaselineMigrateRequest
        {
            PolicyPath = "synthetic.arch.yml",
            BaselinePath = "synthetic.baseline.yml",
            DryRun = true,
        };
        ArchitectureBaselineLookupWork work = new();
        BaselineMigrateOutcome counted = service.MigrateWithWork(request, work);
        string digest = MigrationDigest(counted);
        Measurement[] samples = Measure(() => service.Migrate(request), MigrationDigest);

        WriteRow(new
        {
            Operation = "migrate-v1",
            VariedDimension = variedDimension,
            BaselineEntries = baselineCount,
            Candidates = candidateCount,
            IndexedWork = new
            {
                CandidateRowsIndexed = work.CandidateRowsIndexed,
                CandidateLookups = work.CandidateLookups,
                CandidateMatchesReturned = work.CandidateMatchesReturned,
            },
            CanonicalReportSha256 = digest,
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
            PhaseShare = "not measured: no isolated baseline-migrate phase is exposed",
            RetainedMemory = "not measured",
            PeakProcessMemory = "not measured",
        });
    }

    private static void WriteWaivers(
        string variedDimension, int waiverCount, int unmatchedCount, string sourceRevision, string environment)
    {
        ArchitectureContractDocument policy = CreateWaiverPolicy(waiverCount);
        IReadOnlyList<ArchitectureUnmatchedIgnoredViolation> unmatched = CreateUnmatched(unmatchedCount);
        ArchitectureBaselineLookupWork work = new();
        IReadOnlyList<ArchitectureWaiverLifecycleRecord> counted = ArchitectureWaiverLifecycleEvaluator.Evaluate(
            policy, "strict", unmatched, new DateOnly(2026, 12, 1), work: work);
        string digest = Digest(counted);
        Measurement[] samples = Measure(
            () => ArchitectureWaiverLifecycleEvaluator.Evaluate(policy, "strict", unmatched, new DateOnly(2026, 12, 1)),
            Digest);

        WriteRow(new
        {
            Operation = "waiver-lifecycle",
            VariedDimension = variedDimension,
            Waivers = waiverCount,
            UnmatchedOccurrences = unmatchedCount,
            IndexedWork = new
            {
                Visited = work.UnmatchedRowsVisited,
                UnmatchedRows = work.UnmatchedRowsIndexed,
                Lookups = work.WaiverOccurrenceLookups,
            },
            CanonicalReportSha256 = digest,
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
            PhaseShare = "not measured: no isolated waiver-lifecycle phase is exposed",
            RetainedMemory = "not measured",
            PeakProcessMemory = "not measured",
        });
    }

    private static void WriteApplicability(
        string variedDimension, int ownerCount, int findingCount, string sourceRevision, string environment)
    {
        ArchitectureContractDocument policy = CreateApplicabilityPolicy(ownerCount);
        IReadOnlyList<ArchitectureFinding> findings = CreateApplicabilityFindings(ownerCount, findingCount);
        ArchitectureBaselineLookupWork work = new();
        IReadOnlyList<ArchitectureBaselineCandidate> counted = ArchitectureApplicabilityBaselineCandidateProjector.Project(
            policy, "strict", findings, work);
        string digest = Digest(counted);
        Measurement[] samples = Measure(
            () => ArchitectureApplicabilityBaselineCandidateProjector.Project(policy, "strict", findings),
            Digest);

        WriteRow(new
        {
            Operation = "applicability-projection",
            VariedDimension = variedDimension,
            OwnerDescriptors = ownerCount,
            Findings = findingCount,
            IndexedWork = new { OwnerDescriptorsIndexed = work.OwnerDescriptorsIndexed, OwnerLookups = work.OwnerLookups },
            CanonicalReportSha256 = digest,
            Samples = samples,
            MedianMilliseconds = Median(samples.Select(sample => sample.Milliseconds)),
            MedianAllocatedBytes = Median(samples.Select(sample => sample.AllocatedBytes)),
            SourceRevision = sourceRevision,
            Environment = environment,
            PhaseShare = "not measured: no isolated applicability-projection phase is exposed",
            RetainedMemory = "not measured",
            PeakProcessMemory = "not measured",
        });
    }

    private static Measurement[] Measure<T>(Func<T> operation, Func<T, string> digest)
    {
        _ = digest(operation());
        var samples = new Measurement[SampleCount];
        for (int index = 0; index < samples.Length; index++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var stopwatch = Stopwatch.StartNew();
            T result = operation();
            stopwatch.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            samples[index] = new Measurement(stopwatch.Elapsed.TotalMilliseconds, allocated, digest(result));
        }

        Assert.That(samples.Select(sample => sample.Digest).Distinct().Count(), Is.EqualTo(1),
            "Canonical output changed across repeated samples.");
        return samples;
    }

    private static ArchitectureContractDocument CreatePolicy()
    {
        return new ArchitectureContractDocument
        {
            Version = 1,
            Name = "Synthetic baseline lookup policy",
            Contracts = new ArchitectureContractGroups
            {
                Strict = [new ArchitectureDependencyContract { Id = "synthetic-rule", Name = "synthetic-rule", Source = "Synthetic.Source" }],
            },
        };
    }

    private static ArchitectureBaselineDocument CreateBaseline(int version, int count)
    {
        ArchitectureBaselineIgnoredViolation ignore = CreateIgnore(version);
        return new ArchitectureBaselineDocument
        {
            Version = version,
            Baseline = new ArchitectureBaselineContractGroups
            {
                Strict = [new ArchitectureBaselineContractEntry
                {
                    Id = "synthetic-rule",
                    IgnoredViolations = Enumerable.Range(0, count)
                        .Select(_ => CloneIgnore(ignore))
                        .ToList(),
                }],
            },
        };
    }

    private static ArchitectureBaselineIgnoredViolation CreateIgnore(int version)
    {
        const string SourceType = "Synthetic.SourceType";
        const string ForbiddenReference = "Synthetic.Target";
        if (version == 1)
        {
            return new ArchitectureBaselineIgnoredViolation
            {
                SourceType = SourceType,
                ForbiddenReference = ForbiddenReference,
                Reason = "synthetic baseline",
            };
        }

        ArchitectureViolationIdentity identity = CreateIdentity();
        return ArchitectureBaselineIgnoredViolation.FromIdentity(
            identity, SourceType, ForbiddenReference, "synthetic baseline");
    }

    private static ArchitectureBaselineIgnoredViolation CloneIgnore(ArchitectureBaselineIgnoredViolation source)
    {
        return new ArchitectureBaselineIgnoredViolation
        {
            SourceType = source.SourceType,
            ForbiddenReference = source.ForbiddenReference,
            Reason = source.Reason,
            IdentityVersion = source.IdentityVersion,
            ContractFamily = source.ContractFamily,
            Kind = source.Kind,
            SourceAssembly = source.SourceAssembly,
            SourceMember = source.SourceMember,
            TargetAssembly = source.TargetAssembly,
            TargetType = source.TargetType,
            TargetMember = source.TargetMember,
            Occurrence = source.Occurrence,
            Configuration = source.Configuration,
        };
    }

    private static IReadOnlyList<ArchitectureBaselineCandidate> CreateCandidates(int count, bool structured)
    {
        ArchitectureViolationIdentity identity = CreateIdentity();
        return Enumerable.Range(0, count)
            .Select(_ => new ArchitectureBaselineCandidate(
                "strict", "synthetic-rule", "Synthetic.SourceType", "Synthetic.Target", structured ? identity : null))
            .ToArray();
    }

    private static ArchitectureViolationIdentity CreateIdentity(int occurrence = 0)
    {
        return new ArchitectureViolationIdentity(
            ArchitectureViolationIdentity.CurrentVersion,
            "strict",
            "dependency",
            "synthetic-rule",
            null,
            "Synthetic.SourceType",
            null,
            null,
            null,
            "Synthetic.Target",
            occurrence);
    }

    private static ArchitectureBaselineApplicationService CreateApplicationService(
        ArchitectureBaselineDocument baseline,
        IReadOnlyList<ArchitectureBaselineCandidate> candidates,
        bool useRealGenerator = false)
    {
        ArchitectureContractDocument policy = CreatePolicy();
        IArchitectureBaselineGenerator generator = useRealGenerator
            ? new ArchitectureBaselineGenerator()
            : new FakeBaselineGenerator();
        var runner = new FakeContractRunner(ArchitectureBaselineApplicationServiceHelper.CreateEmptySession(policy))
        {
            BaselineCandidates = candidates,
        };
        var setup = new FakeRunnerSetupService { DocumentToReturn = policy, RunnerToReturn = runner };
        return new ArchitectureBaselineApplicationService(
            setup,
            new FakeContractHandlerRegistry(),
            new FakeContractExecutor(),
            generator,
            new FakeBaselineLoadingService { DocumentToReturn = baseline });
    }

    private static ArchitectureContractDocument CreateWaiverPolicy(int count)
    {
        return new ArchitectureContractDocument
        {
            Version = 2,
            Name = "Synthetic waiver lookup policy",
            Contracts = new ArchitectureContractGroups
            {
                Strict = Enumerable.Range(0, count)
                    .Select(index => new ArchitectureDependencyContract
                    {
                        Id = $"waiver-contract-{index:D6}",
                        Name = $"waiver-contract-{index:D6}",
                        Source = "Synthetic.Source",
                        IgnoredViolations = [new ArchitectureIgnoredViolation
                        {
                            WaiverId = $"ARCH-IGN-{index:D6}",
                            SourceType = "Synthetic.SourceType",
                            ForbiddenReference = "Synthetic.Target",
                            Reason = "synthetic waiver",
                        }],
                    })
                    .ToList(),
            },
        };
    }

    private static IReadOnlyList<ArchitectureUnmatchedIgnoredViolation> CreateUnmatched(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index => new ArchitectureUnmatchedIgnoredViolation(
                $"unmatched-contract-{index:D6}",
                $"unmatched-{index:D6}",
                index,
                "Synthetic.SourceType",
                "Synthetic.Target",
                "synthetic")
            {
                ContractGroup = "strict",
            })
            .ToArray();
    }

    private static ArchitectureContractDocument CreateApplicabilityPolicy(int count)
    {
        return new ArchitectureContractDocument
        {
            Version = 1,
            Name = "Synthetic applicability lookup policy",
            Contracts = new ArchitectureContractGroups
            {
                StrictLayoutConventionApplicability = Enumerable.Range(0, count)
                    .Select(index => new ArchitectureLayoutConventionApplicabilityContract
                    {
                        Id = $"owner-{index:D6}",
                        Name = $"owner-{index:D6}",
                        Scope = ".",
                    })
                    .ToList(),
            },
        };
    }

    private static IReadOnlyList<ArchitectureFinding> CreateApplicabilityFindings(int ownerCount, int findingCount)
    {
        string ownerId = $"owner-{ownerCount - 1:D6}";
        var findings = new ArchitectureFinding[findingCount];
        for (int index = 0; index < findings.Length; index++)
        {
            string controlIdentity = $"synthetic-control-{index:D6}";
            var provenance = new ArchitectureApplicabilityProvenance(
                "layout_convention_applicability", controlIdentity, ownerId);
            var reason = new ArchitectureApplicabilityReason(
                ArchitectureApplicabilityReasonCodes.MissingRequiredInput, provenance);
            var diagnostic = new ArchitectureApplicabilityDiagnostic(
                ownerId,
                ownerId,
                controlIdentity,
                "layout_convention_applicability",
                ArchitectureApplicabilityMembership.Required,
                ArchitectureApplicabilityRecordState.Unassessable,
                ArchitectureApplicabilityRecordState.Unassessable,
                reason,
                provenance);
            findings[index] = ArchitectureFindingMapper.FromApplicabilityDiagnostic(diagnostic, "strict");
        }

        return findings;
    }

    private static string ComparisonDigest(ArchitectureBaselineComparisonResult result)
    {
        return Digest(new
        {
            result.New,
            result.Frozen,
            result.Resolved,
            result.ConfigurationErrors,
            result.OutOfScope,
            result.Ambiguous,
        });
    }

    private static string MigrationDigest(BaselineMigrateOutcome outcome)
    {
        return Digest(new
        {
            outcome.Succeeded,
            outcome.Yaml,
            outcome.MatchedCount,
            outcome.StaleCount,
            outcome.AmbiguousCount,
            outcome.Report,
            outcome.ConfigurationViolations,
            outcome.Error,
        });
    }

    private static string Digest<T>(T value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    }

    private static void WriteRow<T>(T row)
    {
        TestContext.Out.WriteLine(JsonSerializer.Serialize(row));
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private static long Median(IEnumerable<long> values)
    {
        long[] sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private sealed record Measurement(double Milliseconds, long AllocatedBytes, string Digest);
}
