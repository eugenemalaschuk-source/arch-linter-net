using System.Diagnostics;
using System.Globalization;
using System.Text;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.History;
using ArchLinterNet.Core.History.Analysis;
using ArchLinterNet.Core.History.Evidence;
using ArchLinterNet.Core.Tests.History;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

internal static class HistoryBottleneckScorerPhaseShareHarness
{
    public static TaskPipelinePhaseEvidence Capture(BenchmarkHistoryWorkloadInput input, int sampleCount)
    {
        var commitCount = input.Dimensions["commit_count"];
        using var repository = GitTestRepository.Create();
        ImportTaskHistory(repository, input);

        var request = new HistoryIngestionRequest(
            repository.Path,
            repository.Git("rev-list", "--max-parents=0", "HEAD").Trim(),
            repository.Head());
        VerifyWarmup(request, input, commitCount);

        List<TaskPipelinePhaseSample> samples = new(sampleCount);
        for (int sampleOrdinal = 0; sampleOrdinal < sampleCount; sampleOrdinal++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            IngestedHistorySnapshot ingestion = CaptureIngestedHistory(request, input.WorkloadId);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

            long start = Stopwatch.GetTimestamp();
            HistoryBottleneckAnalysis directAnalysis = HistoryBottleneckScorer.Score(
                ingestion.Commits,
                ingestion.Graph,
                ingestion.Configuration);
            decimal targetScorerMilliseconds = (decimal)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            string directIdentity = HistoryBottleneckScorerBenchmarkHarness.EvidenceIdentity(directAnalysis);
            Assert.That(directIdentity, Is.EqualTo(ingestion.CanonicalEvidenceSha256), input.WorkloadId);
            int pairCount = directAnalysis.GetFindings().Single().RawEvidence.IndependentTaskPairs.Count;
            Assert.That(pairCount, Is.EqualTo(ingestion.PairCount));
            GC.KeepAlive(directAnalysis);

            samples.Add(new TaskPipelinePhaseSample(
                ingestion.FullIngestionMilliseconds,
                ingestion.ScoringPhaseMilliseconds,
                targetScorerMilliseconds,
                pairCount,
                directIdentity));
        }

        decimal medianFullIngestion = Median(samples.Select(static sample => sample.FullIngestionMilliseconds));
        decimal medianScoringPhase = Median(samples.Select(static sample => sample.ScoringPhaseMilliseconds));
        decimal medianTargetScorer = Median(samples.Select(static sample => sample.TargetScorerMilliseconds));
        decimal? scorerShareOfScoringPhase = medianTargetScorer < medianScoringPhase
            ? medianTargetScorer / medianScoringPhase
            : null;
        decimal? scorerShareOfCoreIngestion = medianTargetScorer < medianFullIngestion
            ? medianTargetScorer / medianFullIngestion
            : null;
        decimal? maximumCoreIngestionSpeedup = scorerShareOfCoreIngestion is not null
            ? 1m / (1m - scorerShareOfCoreIngestion.Value)
            : null;
        TestContext.Out.WriteLine(
            $"task_occurrence_phase_share workload={input.WorkloadId}; " +
            $"full_ingestion_median_ms={medianFullIngestion:F3}; scoring_phase_median_ms={medianScoringPhase:F3}; " +
            $"target_scorer_median_ms={medianTargetScorer:F3}; " +
            $"share_of_scoring_phase={scorerShareOfScoringPhase?.ToString("P2", CultureInfo.InvariantCulture) ?? "not measured"}; " +
            $"share_of_core_ingestion={scorerShareOfCoreIngestion?.ToString("P2", CultureInfo.InvariantCulture) ?? "not measured"}; " +
            $"max_core_ingestion_speedup={maximumCoreIngestionSpeedup?.ToString("F3", CultureInfo.InvariantCulture) ?? "not measured"}x");

        return new TaskPipelinePhaseEvidence(
            input.WorkloadId,
            "HistoryIngestionService.Ingest wall time and its scoring phase over a real temporary Git history; direct HistoryBottleneckScorer.Score is timed separately on the resulting canonical input after the prior ingestion result is collected outside the scorer timer. Git fixture construction, CLI process startup, report serialization, and publication are outside the timed ingestion boundary.",
            commitCount,
            input.Dimensions["task_count"],
            samples[0].IndependentTaskPairCount,
            medianFullIngestion,
            medianScoringPhase,
            medianTargetScorer,
            scorerShareOfScoringPhase,
            scorerShareOfCoreIngestion,
            maximumCoreIngestionSpeedup,
            samples);
    }

    private static void VerifyWarmup(HistoryIngestionRequest request, BenchmarkHistoryWorkloadInput input, int commitCount)
    {
        HistoryIngestionOutcome outcome = HistoryIngestionService.Default.Ingest(request);
        Assert.That(outcome.Succeeded, Is.True,
            $"The full ingestion phase-share warmup failed: {outcome.Diagnostic?.Message}");
        HistoryIngestionResult result = outcome.Result!;
        Assert.That(result.LogicalFiles, Has.Count.EqualTo(1));
        Assert.That(result.LogicalFiles[0].Events, Has.Count.EqualTo(commitCount));
        Assert.That(result.BottleneckAnalysis.GetFindings().Single().RawEvidence.IndependentTaskPairs,
            Has.Count.EqualTo((long)input.Dimensions["task_count"] * (input.Dimensions["task_count"] - 1) / 2));
    }

    private static IngestedHistorySnapshot CaptureIngestedHistory(HistoryIngestionRequest request, string workloadId)
    {
        HistoryIngestionTiming timing = new();
        long start = Stopwatch.GetTimestamp();
        HistoryIngestionOutcome outcome = HistoryIngestionService.Default.Ingest(request, timing);
        decimal fullIngestionMilliseconds = (decimal)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Assert.That(outcome.Succeeded, Is.True,
            $"The full ingestion phase-share sample failed: {outcome.Diagnostic?.Message}");
        HistoryIngestionResult result = outcome.Result!;
        int pairCount = result.BottleneckAnalysis.GetFindings().Single().RawEvidence.IndependentTaskPairs.Count;
        Assert.That(pairCount, Is.GreaterThan(0), workloadId);
        return new IngestedHistorySnapshot(
            fullIngestionMilliseconds,
            ReadPhaseMilliseconds(timing, "scoring"),
            result.Commits,
            result.CoChangeGraph,
            result.Configuration,
            HistoryBottleneckScorerBenchmarkHarness.EvidenceIdentity(result.BottleneckAnalysis),
            pairCount);
    }

    private static decimal ReadPhaseMilliseconds(HistoryIngestionTiming timing, string phaseName)
    {
        string phase = timing.Format()
            .Split(';', StringSplitOptions.TrimEntries)
            .Single(part => part.StartsWith($"{phaseName}=", StringComparison.Ordinal));
        return decimal.Parse(phase.Split('=', 2)[1], CultureInfo.InvariantCulture);
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] ordered = values.Order().ToArray();
        return ordered[ordered.Length / 2];
    }

    private static void ImportTaskHistory(GitTestRepository repository, BenchmarkHistoryWorkloadInput input)
    {
        var commitCount = input.Dimensions["commit_count"];
        var taskOrdinalsByCommit = input.Records
            .Where(static record => record.Kind == "task_commit_occurrence")
            .GroupBy(static record => record.First)
            .ToDictionary(
                static group => group.Key,
                static group => group.Select(static record => record.Second
                        ?? throw new InvalidOperationException("Task occurrence omitted its task ordinal."))
                    .Order()
                    .ToArray());
        StringBuilder stream = new();
        string baselineContent = "namespace Benchmark; public static class Revision { public const int Value = -1; }";
        stream.Append("commit refs/heads/main\n")
            .Append("mark :1\n")
            .Append("author Fixture Author <fixture@example.com> 1699996400 +0000\n")
            .Append("committer Fixture Author <fixture@example.com> 1699996400 +0000\n")
            .Append("data 16\nfixture baseline\n")
            .Append("M 100644 inline src/shared.cs\n")
            .Append("data ").Append(Encoding.UTF8.GetByteCount(baselineContent)).Append('\n')
            .Append(baselineContent).Append('\n');
        for (int commitIndex = 0; commitIndex < commitCount; commitIndex++)
        {
            int[] taskOrdinals = taskOrdinalsByCommit.GetValueOrDefault(commitIndex, []);
            Assert.That(taskOrdinals, Is.Not.Empty, $"The sparse phase-share shape omitted commit {commitIndex}.");
            string message = string.Join(' ', taskOrdinals.Select(static ordinal => $"#{ordinal + 1}"));
            string content = $"namespace Benchmark; public static class Revision {{ public const int Value = {commitIndex}; }}";
            int timestamp = checked(1_700_000_000 + commitIndex * 3_600);
            stream.Append("commit refs/heads/main\n")
                .Append("mark :").Append(commitIndex + 2).Append('\n')
                .Append("author Fixture Author <fixture@example.com> ").Append(timestamp).Append(" +0000\n")
                .Append("committer Fixture Author <fixture@example.com> ").Append(timestamp).Append(" +0000\n")
                .Append("data ").Append(Encoding.UTF8.GetByteCount(message)).Append('\n')
                .Append(message).Append('\n')
                .Append("from :").Append(commitIndex + 1).Append('\n');

            stream.Append("M 100644 inline src/shared.cs\n")
                .Append("data ").Append(Encoding.UTF8.GetByteCount(content)).Append('\n')
                .Append(content).Append('\n');
        }

        stream.Append("done\n");
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = repository.Path,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("fast-import");
        startInfo.ArgumentList.Add("--quiet");
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git fast-import for the phase-share history.");
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        byte[] payload = Encoding.UTF8.GetBytes(stream.ToString());
        process.StandardInput.BaseStream.Write(payload);
        process.StandardInput.Close();
        Task.WaitAll(outputTask, errorTask);
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git fast-import failed: {errorTask.Result}{outputTask.Result}");
    }
}

internal sealed record IngestedHistorySnapshot(
    decimal FullIngestionMilliseconds,
    decimal ScoringPhaseMilliseconds,
    IReadOnlyList<CommitEvidence> Commits,
    CoChangeGraph Graph,
    HistoryAnalysisConfiguration Configuration,
    string CanonicalEvidenceSha256,
    int PairCount);

internal sealed record TaskPipelinePhaseSample(
    decimal FullIngestionMilliseconds,
    decimal ScoringPhaseMilliseconds,
    decimal TargetScorerMilliseconds,
    int IndependentTaskPairCount,
    string CanonicalEvidenceSha256);

internal sealed record TaskPipelinePhaseEvidence(
    string WorkloadId,
    string MeasurementBoundary,
    int FileCommitCount,
    int TaskKeyCount,
    int IndependentTaskPairCount,
    decimal MedianFullIngestionMilliseconds,
    decimal MedianScoringPhaseMilliseconds,
    decimal MedianTargetScorerMilliseconds,
    decimal? TargetScorerShareOfScoringPhase,
    decimal? TargetScorerShareOfCoreIngestion,
    decimal? MaximumCoreIngestionSpeedupIfScorerTimeWereZero,
    IReadOnlyList<TaskPipelinePhaseSample> Samples);
