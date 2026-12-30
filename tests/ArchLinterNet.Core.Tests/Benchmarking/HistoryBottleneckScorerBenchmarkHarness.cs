using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.History.Analysis;
using ArchLinterNet.Core.History.Configuration;
using ArchLinterNet.Core.History.Evidence;
using ArchLinterNet.Core.History.Git;
using ArchLinterNet.Core.History.Tasks;
using ArchLinterNet.Core.Resolution;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
[NonParallelizable]
public sealed class HistoryBottleneckScorerBenchmarkHarness
{
    private const int SampleCount = 3;
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    [Test]
    public void CatalogTaskOccurrenceShapes_RehydrateToStableSingleFileEvidence()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput[] inputs = ReadTaskOccurrenceWorkloads(repositoryRoot)
            .Where(static input => input.WorkloadId is "synthetic-history-task-sparse-small" or
                "synthetic-history-task-overlap-small")
            .ToArray();

        Assert.That(inputs, Has.Length.EqualTo(2));
        foreach (BenchmarkHistoryWorkloadInput input in inputs)
        {
            ScorerFixture first = CreateFixture(input);
            ScorerFixture replay = CreateFixture(input);
            string firstIdentity = EvidenceIdentity(Score(first));
            string replayIdentity = EvidenceIdentity(Score(replay));

            Assert.Multiple(() =>
            {
                Assert.That(first.File.Events, Has.Count.EqualTo(input.Dimensions["commit_count"]));
                Assert.That(first.TaskKeys, Has.Count.EqualTo(input.Dimensions["task_count"]));
                Assert.That(first.TaskKeyCommitOccurrences, Is.EqualTo(input.Dimensions["occurrence_count"]));
                Assert.That(firstIdentity, Is.EqualTo(replayIdentity), input.WorkloadId);
            });
        }
    }

    [Test]
    [Explicit("Environment-sensitive before/after evidence for issue #1139; uses #502/#1123 History workloads.")]
    [CancelAfter(600_000)]
    public void CaptureScorerEvidence()
    {
        string stage = Environment.GetEnvironmentVariable("ARCH_LINTERNET_BOTTLENECK_CAPTURE_STAGE") ?? string.Empty;
        Assert.That(stage, Is.AnyOf("before", "after"),
            "Set ARCH_LINTERNET_BOTTLENECK_CAPTURE_STAGE to before or after.");

        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput[] inputs = ReadTaskOccurrenceWorkloads(repositoryRoot).ToArray();
        List<WorkloadEvidence> workloads = [];
        foreach (BenchmarkHistoryWorkloadInput input in inputs)
        {
            ScorerFixture fixture = CreateFixture(input);
            workloads.Add(CaptureWorkload(input, fixture));
        }

        TaskPipelinePhaseEvidence phaseEvidence = HistoryBottleneckScorerPhaseShareHarness.Capture(
            inputs.Single(static input =>
                input.Family == "task_commit_occurrences_sparse" && input.Dimensions["task_count"] == 1000),
            SampleCount);

        string? revisionOverride = Environment.GetEnvironmentVariable("ARCH_LINTERNET_BENCHMARK_REVISION");
        bool sourceRevisionWasOverridden = !string.IsNullOrWhiteSpace(revisionOverride);
        string sourceRevision = sourceRevisionWasOverridden
            ? revisionOverride!.Trim()
            : ReadSourceRevision(repositoryRoot);
        bool checkoutWasDirty = IsCheckoutDirty(repositoryRoot);
        string scorerSourceSha256 = ReadScorerSourceSha256(repositoryRoot);
        var evidence = new
        {
            schemaVersion = "issue-1139-bottleneck-scorer-evidence/v1",
            captureStage = stage,
            capturedAtUtc = DateTimeOffset.UtcNow,
            sourceRevision,
            sourceRevisionWasOverridden,
            checkoutWasDirty,
            scorerSourceSha256,
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            serverGc = System.Runtime.GCSettings.IsServerGC,
            buildConfiguration = BuildConfiguration(),
            measurementBoundary = "HistoryBottleneckScorer.Score over prebuilt canonical CommitEvidence and CoChangeGraph",
            endToEndPhaseShare = new
            {
                status = "measured",
                measurementBoundary = phaseEvidence.MeasurementBoundary,
                workloadId = phaseEvidence.WorkloadId,
                fileCommitCount = phaseEvidence.FileCommitCount,
                taskKeyCount = phaseEvidence.TaskKeyCount,
                independentTaskPairCount = phaseEvidence.IndependentTaskPairCount,
                medianFullIngestionMilliseconds = phaseEvidence.MedianFullIngestionMilliseconds,
                medianScoringPhaseMilliseconds = phaseEvidence.MedianScoringPhaseMilliseconds,
                medianTargetScorerMilliseconds = phaseEvidence.MedianTargetScorerMilliseconds,
                targetScorerShareOfScoringPhase = phaseEvidence.TargetScorerShareOfScoringPhase,
                targetScorerShareOfCoreIngestion = phaseEvidence.TargetScorerShareOfCoreIngestion,
                maximumCoreIngestionSpeedupIfScorerTimeWereZero = phaseEvidence.MaximumCoreIngestionSpeedupIfScorerTimeWereZero,
                cliStartupAndReportSerialization = "not measured; the Core ingestion bound is an upper bound for complete CLI speedup because process startup and report publication add time outside this measured boundary.",
                samples = phaseEvidence.Samples.Select(static sample => new
                {
                    sample.FullIngestionMilliseconds,
                    sample.ScoringPhaseMilliseconds,
                    sample.TargetScorerMilliseconds,
                    sample.IndependentTaskPairCount,
                    sample.CanonicalEvidenceSha256
                }).ToArray()
            },
            preImplementationEffectContract = new
            {
                expectedLocalWork = "For sparse T=C with one task occurrence per commit, replace 2*C*choose(T,2) full-history commit-entry scans with U indexed occurrences, exactly 2*choose(T,2) pair-list operand visits, and required exclusive ID/provenance materialization. Across arbitrary shapes, pair-list operand visits are bounded by 2*(T-1)*U.",
                successCriterion = "At T=1000, require exactly 999000 posting-entry visits and at least 2x lower median scorer time with identical pair-evidence SHA-256; at T=100 and all overlap shapes, no repeatable median slowdown above 10% or allocation increase above 25%.",
                killCriterion = "Reject on any canonical evidence mismatch, pair-list operand visits above 2*(T-1)*U (with exact 2*choose(T,2) visits required for the sparse shape), less than 2x median scorer improvement at T=1000, or repeatable small/overlap resource regression beyond the thresholds above.",
                endToEndSpeedupBound = "Use the measured scorer share of the full Core ingestion call for an Amdahl upper bound; the bound is explicitly limited because CLI startup and report publication are outside the measured boundary."
            },
            peakProcessMemory = new
            {
                status = "not_measured",
                reason = "The harness records approximate retained managed-heap delta, not process peak working set."
            },
            workloads = workloads.Select(SerializeWorkloadEvidence).ToArray()
        };

        string evidenceDirectory = Path.Combine(
            repositoryRoot,
            "docs",
            "internal",
            "large-solution-benchmarking",
            "evidence",
            "issue-1139");
        Directory.CreateDirectory(evidenceDirectory);
        string evidencePath = Path.Combine(evidenceDirectory, stage == "before" ? "before.json" : "after.json");
        byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(evidence, _jsonOptions);
        File.WriteAllBytes(evidencePath, serialized);

        TestContext.Out.WriteLine($"Captured issue #1139 {stage} evidence: {evidencePath}");
        TestContext.Out.WriteLine(Encoding.UTF8.GetString(serialized));
    }

    private static WorkloadEvidence CaptureWorkload(BenchmarkHistoryWorkloadInput input, ScorerFixture fixture)
    {
        HistoryBottleneckAnalysis warmup = Score(fixture);
        string canonicalIdentity = EvidenceIdentity(warmup);
        GC.KeepAlive(warmup);

        List<ScorerSample> samples = new(SampleCount);
        for (int sampleOrdinal = 0; sampleOrdinal < SampleCount; sampleOrdinal++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            HistoryBottleneckAnalysis analysis = Score(fixture);
            decimal scorerMilliseconds = (decimal)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            long heapAfter = GC.GetTotalMemory(forceFullCollection: true);
            string sampleIdentity = EvidenceIdentity(analysis);
            GC.KeepAlive(analysis);

            Assert.That(sampleIdentity, Is.EqualTo(canonicalIdentity), input.WorkloadId);
            HistoryBottleneckFinding finding = analysis.GetFindings().Single();
            byte[] evidenceBytes = SerializeEvidence(analysis);
            samples.Add(new ScorerSample(
                scorerMilliseconds,
                allocatedBytes,
                heapAfter - heapBefore,
                finding.RawEvidence.IndependentTaskPairs.Count,
                finding.RawEvidence.IndependentTaskPairs.Sum(static pair =>
                    pair.FirstExclusiveCommitIds.Count + pair.SecondExclusiveCommitIds.Count),
                finding.RawEvidence.IndependentTaskPairs.Sum(static pair =>
                    pair.FirstProvenance.Count + pair.SecondProvenance.Count),
                evidenceBytes.Length,
                Convert.ToHexString(SHA256.HashData(evidenceBytes)).ToLowerInvariant()));
        }

        int candidatePairCount = checked(fixture.TaskKeys.Count * (fixture.TaskKeys.Count - 1) / 2);
        long baselineFullHistoryEntries = checked(2L * fixture.File.Events.Count * candidatePairCount);
        long indexedPairListEntries = checked((long)(fixture.TaskKeys.Count - 1) * fixture.TaskKeyCommitOccurrences);
        HistoryBottleneckScorer.TaskPairEvidenceWork pairWork = CapturePairWork(fixture);
        return new WorkloadEvidence(
            input.WorkloadId,
            input.Family,
            input.InputSha256,
            input.Dimensions,
            "all catalog commit rows are projected onto one src/shared.cs scored-file candidate",
            fixture.File.Events.Count,
            fixture.TaskKeys.Count,
            fixture.TaskKeyCommitOccurrences,
            candidatePairCount,
            baselineFullHistoryEntries,
            indexedPairListEntries,
            pairWork.IndexedTaskOccurrences,
            pairWork.PairOccurrenceEntriesExamined,
            pairWork.ExclusiveCommitIdRecords,
            pairWork.ProvenanceRecords,
            canonicalIdentity,
            samples);
    }

    private static HistoryBottleneckScorer.TaskPairEvidenceWork CapturePairWork(ScorerFixture fixture)
    {
        HistoryBottleneckScorer.TaskPairEvidenceBuild result =
            HistoryBottleneckScorer.BuildTaskPairEvidence(fixture.Commits, captureWork: true);
        HistoryBottleneckScorer.TaskPairEvidenceWork work = result.Work
            ?? throw new InvalidOperationException("The focused pair-work capture did not return counters.");
        int expectedPairCount = Score(fixture).GetFindings().Single().RawEvidence.IndependentTaskPairs.Count;
        Assert.That(result.TaskKeys, Is.EqualTo(fixture.TaskKeys));
        Assert.That(result.Pairs, Has.Count.EqualTo(expectedPairCount));
        Assert.That(work.IndexedTaskOccurrences, Is.EqualTo(fixture.TaskKeyCommitOccurrences));
        Assert.That(work.ExclusiveCommitIdRecords, Is.EqualTo(result.Pairs.Sum(static pair =>
            pair.FirstExclusiveCommitIds.Count + pair.SecondExclusiveCommitIds.Count)));
        Assert.That(work.ProvenanceRecords, Is.EqualTo(result.Pairs.Sum(static pair =>
            pair.FirstProvenance.Count + pair.SecondProvenance.Count)));
        return work;
    }

    internal static IEnumerable<BenchmarkHistoryWorkloadInput> ReadTaskOccurrenceWorkloads(string repositoryRoot)
    {
        return BenchmarkHistoryInputFactory.ReadCatalog(repositoryRoot)
            .Where(static input => input.OwnerIssue == "#1139")
            .OrderBy(static input => input.WorkloadId, StringComparer.Ordinal);
    }

    internal static ScorerFixture CreateFixture(BenchmarkHistoryWorkloadInput input)
    {
        int commitCount = input.Dimensions["commit_count"];
        List<BenchmarkHistoryInputRecord>[] taskRowsByCommit = Enumerable.Range(0, commitCount)
            .Select(static _ => new List<BenchmarkHistoryInputRecord>())
            .ToArray();
        foreach (BenchmarkHistoryInputRecord row in input.Records.Where(static record => record.Kind == "task_commit_occurrence"))
            taskRowsByCommit[row.First].Add(row);

        List<CommitEvidence> commits = new(commitCount);
        int taskKeyCommitOccurrences = 0;
        for (int commitIndex = 0; commitIndex < commitCount; commitIndex++)
        {
            StringBuilder message = new();
            List<TaskKeyMatch> matches = [];
            foreach (BenchmarkHistoryInputRecord row in taskRowsByCommit[commitIndex].OrderBy(static record => record.Second))
            {
                var taskOrdinal = row.Second ?? throw new InvalidOperationException("Task occurrence omitted its task ordinal.");
                string matchedText = row.Value?.Split('|', 2)[0]
                    ?? throw new InvalidOperationException("Task occurrence omitted its source message.");
                if (message.Length > 0)
                    message.Append(' ');

                int spanStart = message.Length;
                message.Append(matchedText);
                int spanEnd = message.Length;
                TaskKey key = new("issue", new BigInteger(taskOrdinal + 1));
                matches.Add(new TaskKeyMatch("issue", key, spanStart, spanEnd, matchedText));
            }

            TaskKey[] taskKeys = matches.Select(static match => match.Key).Distinct().Order().ToArray();
            taskKeyCommitOccurrences += taskKeys.Length;
            var id = CommitId(commitIndex + 1);
            byte[] header = Encoding.UTF8.GetBytes($"Benchmark <benchmark@example.invalid> {commitIndex} +0000");
            var identity = GitIdentityHeader.Parse("committer", header, id);
            var commit = new GitCommit(ParseId(id), default, [], identity, identity, [], Encoding.UTF8.GetBytes(message.ToString()));
            commits.Add(new CommitEvidence(commit, "benchmark@example.invalid", matches, taskKeys));
        }

        FileEvent[] events = commits.Select(static commit => new FileEvent(
            commit.Commit.Id.Hex,
            FileEventKind.Modify,
            LineCountStatus.Text,
            0,
            0,
            null,
            null)).ToArray();
        var file = new LogicalFile("src/shared.cs", [], events);
        var configuration = new HistoryAnalysisConfiguration();
        CoChangeGraph graph = new CoChangeGraphBuilder(configuration).Build([file], commits, []);
        return new ScorerFixture(
            file,
            commits,
            graph,
            configuration,
            commits.SelectMany(static commit => commit.TaskKeys).Distinct().Order().ToArray(),
            taskKeyCommitOccurrences);
    }

    private static HistoryBottleneckAnalysis Score(ScorerFixture fixture)
    {
        return HistoryBottleneckScorer.Score(fixture.Commits, fixture.Graph, fixture.Configuration);
    }

    internal static string EvidenceIdentity(HistoryBottleneckAnalysis analysis)
    {
        return Convert.ToHexString(SHA256.HashData(SerializeEvidence(analysis))).ToLowerInvariant();
    }

    private static byte[] SerializeEvidence(HistoryBottleneckAnalysis analysis)
    {
        object payload = analysis.GetFindings().Select(static finding => new
        {
            finding.CanonicalPath,
            category = finding.Category.ToString(),
            score = finding.Score.ToString("F9", CultureInfo.InvariantCulture),
            components = new
            {
                independentTask = finding.Components.IndependentTask.ToString("F9", CultureInfo.InvariantCulture),
                author = finding.Components.Author.ToString("F9", CultureInfo.InvariantCulture),
                temporal = finding.Components.Temporal.ToString("F9", CultureInfo.InvariantCulture),
                degree = finding.Components.Degree.ToString("F9", CultureInfo.InvariantCulture),
                centrality = finding.Components.Centrality.ToString("F9", CultureInfo.InvariantCulture)
            },
            taskKeys = finding.RawEvidence.TaskKeys.Select(static key => key.ToString()).ToArray(),
            pairs = finding.RawEvidence.IndependentTaskPairs.Select(static pair => new
            {
                first = pair.First.ToString(),
                second = pair.Second.ToString(),
                firstExclusiveCommitIds = pair.FirstExclusiveCommitIds,
                secondExclusiveCommitIds = pair.SecondExclusiveCommitIds,
                firstProvenance = SerializeProvenance(pair.FirstProvenance),
                secondProvenance = SerializeProvenance(pair.SecondProvenance),
                firstInterval = new
                {
                    startEpochSecond = pair.FirstInterval.StartEpochSecond.ToString(CultureInfo.InvariantCulture),
                    endEpochSecond = pair.FirstInterval.EndEpochSecond.ToString(CultureInfo.InvariantCulture)
                },
                secondInterval = new
                {
                    startEpochSecond = pair.SecondInterval.StartEpochSecond.ToString(CultureInfo.InvariantCulture),
                    endEpochSecond = pair.SecondInterval.EndEpochSecond.ToString(CultureInfo.InvariantCulture)
                },
                gapSeconds = pair.GapSeconds.ToString(CultureInfo.InvariantCulture),
                daysBetween = pair.DaysBetween.ToString(CultureInfo.InvariantCulture),
                temporalProximity = pair.TemporalProximity.ToString("F9", CultureInfo.InvariantCulture)
            }).ToArray()
        }).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(payload);
    }

    private static object[] SerializeProvenance(IReadOnlyList<BottleneckTaskProvenance> provenance)
    {
        return provenance.Select(static record => (object)new
        {
            record.CommitId,
            record.Match.ExtractorId,
            key = record.Match.Key.ToString(),
            record.Match.SpanStart,
            record.Match.SpanEnd,
            record.Match.MatchedText
        }).ToArray();
    }

    private static object SerializeWorkloadEvidence(WorkloadEvidence workload)
    {
        return new
        {
            workload.WorkloadId,
            workload.Family,
            workload.CatalogInputSha256,
            workload.Dimensions,
            workload.ScoredShape,
            workload.FileCommitCount,
            workload.TaskKeyCount,
            workload.TaskKeyCommitOccurrenceCount,
            workload.CandidateTaskPairCount,
            workload.BaselineFullHistoryCommitEntriesPerRun,
            workload.IndexedPairListEntriesByPostingLengthModel,
            workload.IndexedTaskOccurrences,
            workload.PairOccurrenceEntriesExamined,
            workload.ExclusiveCommitIdRecords,
            workload.ProvenanceRecords,
            workload.CanonicalEvidenceSha256,
            Samples = workload.Samples.Select(static sample => new
            {
                sample.ScorerMilliseconds,
                sample.AllocatedBytes,
                sample.ApproximateLiveHeapDeltaBytes,
                sample.IndependentTaskPairCount,
                sample.ExclusiveCommitIdCount,
                sample.ProvenanceRecordCount,
                sample.PairEvidenceProjectionBytes,
                sample.PairEvidenceProjectionSha256
            }).ToArray()
        };
    }

    private static string CommitId(int sequence)
    {
        byte[] bytes = new byte[20];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), sequence);
        return GitObjectId.FromBytes(bytes).Hex;
    }

    private static GitObjectId ParseId(string id)
    {
        if (!GitObjectId.TryParseHex(id, 20, out GitObjectId parsed))
            throw new InvalidOperationException($"Failed to parse benchmark commit ID '{id}'.");
        return parsed;
    }

    private static string ReadSourceRevision(string repositoryRoot)
    {
        using Process process = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Failed to start git to read the source revision.");
        string revision = process.StandardOutput.ReadToEnd().Trim();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(error);
        return revision;
    }

    private static bool IsCheckoutDirty(string repositoryRoot)
    {
        using Process process = Process.Start(new ProcessStartInfo("git", "status --porcelain --untracked-files=all")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Failed to start git to read the checkout state.");
        string status = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(error);
        return !string.IsNullOrWhiteSpace(status);
    }

    private static string ReadScorerSourceSha256(string repositoryRoot)
    {
        string sourcePath = Path.Combine(
            repositoryRoot,
            "src",
            "ArchLinterNet.Core",
            "History",
            "Analysis",
            "HistoryBottleneckScorer.cs");
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))).ToLowerInvariant();
    }

    private static string BuildConfiguration()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    internal sealed record ScorerFixture(
        LogicalFile File,
        IReadOnlyList<CommitEvidence> Commits,
        CoChangeGraph Graph,
        HistoryAnalysisConfiguration Configuration,
        IReadOnlyList<TaskKey> TaskKeys,
        int TaskKeyCommitOccurrences);

    private sealed record ScorerSample(
        decimal ScorerMilliseconds,
        long AllocatedBytes,
        long ApproximateLiveHeapDeltaBytes,
        int IndependentTaskPairCount,
        long ExclusiveCommitIdCount,
        long ProvenanceRecordCount,
        int PairEvidenceProjectionBytes,
        string PairEvidenceProjectionSha256);

    private sealed record WorkloadEvidence(
        string WorkloadId,
        string Family,
        string CatalogInputSha256,
        IReadOnlyDictionary<string, int> Dimensions,
        string ScoredShape,
        int FileCommitCount,
        int TaskKeyCount,
        int TaskKeyCommitOccurrenceCount,
        int CandidateTaskPairCount,
        long BaselineFullHistoryCommitEntriesPerRun,
        long IndexedPairListEntriesByPostingLengthModel,
        long IndexedTaskOccurrences,
        long PairOccurrenceEntriesExamined,
        long ExclusiveCommitIdRecords,
        long ProvenanceRecords,
        string CanonicalEvidenceSha256,
        IReadOnlyList<ScorerSample> Samples);

}
