using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.History;
using ArchLinterNet.Core.History.Analysis;
using ArchLinterNet.Core.History.Configuration;
using ArchLinterNet.Core.History.Evidence;
using ArchLinterNet.Core.History.Git;
using ArchLinterNet.Core.History.Reporting;
using ArchLinterNet.Core.History.Tasks;
using ArchLinterNet.Core.Resolution;
using ArchLinterNet.Core.Tests.Benchmarking;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.History;

[TestFixture]
public sealed class HistoryBottleneckScorerTests
{
    private static readonly string[] _issue1Issue2TaskKeys = ["issue#1", "issue#2"];
    private static readonly string[] _issue101Issue102TaskKeys = ["issue#101", "issue#102"];

    [Test]
    public void LeadingZeroSpellingsShareOneTaskWhilePairExclusiveEvidenceEstablishesIndependence()
    {
        using GitTestRepository repository = GitTestRepository.Create();
        repository.Write("X.cs", "one\n");
        string first = repository.Commit("base");
        repository.Write("X.cs", "two\n");
        repository.Commit("first #001");
        repository.Write("X.cs", "three\n");
        repository.Commit("shared #1 #2");
        repository.Write("X.cs", "four\n");
        string last = repository.Commit("second #2");

        HistoryBottleneckFinding finding = HistoryIngestionFixture.Succeed(repository, first, last)
            .BottleneckAnalysis.GetFindings().Single();
        BottleneckTaskPair pair = finding.RawEvidence.IndependentTaskPairs.Single();

        Assert.Multiple(() =>
        {
            Assert.That(finding.RawEvidence.TaskKeys.Select(static key => key.ToString()), Is.EqualTo(_issue1Issue2TaskKeys));
            Assert.That(finding.RawEvidence.IndependentTaskSpread, Is.EqualTo(2));
            Assert.That(pair.First.ToString(), Is.EqualTo("issue#1"));
            Assert.That(pair.Second.ToString(), Is.EqualTo("issue#2"));
            Assert.That(pair.FirstExclusiveCommitIds, Has.Count.EqualTo(1));
            Assert.That(pair.SecondExclusiveCommitIds, Has.Count.EqualTo(1));
            Assert.That(pair.DaysBetween, Is.EqualTo(BigInteger.One));
            Assert.That(pair.TemporalProximity, Is.EqualTo(0.500000000m));
        });
    }

    [Test]
    public void OneMultiReferenceCommitDoesNotEstablishIndependence()
    {
        using GitTestRepository repository = GitTestRepository.Create();
        repository.Write("X.cs", "one\n");
        string first = repository.Commit("base");
        repository.Write("X.cs", "two\n");
        string last = repository.Commit("shared #101 #102");

        HistoryBottleneckFinding finding = HistoryIngestionFixture.Succeed(repository, first, last)
            .BottleneckAnalysis.GetFindings().Single();

        Assert.Multiple(() =>
        {
            Assert.That(finding.RawEvidence.TaskKeys.Select(static key => key.ToString()), Is.EqualTo(_issue101Issue102TaskKeys));
            Assert.That(finding.RawEvidence.IndependentTaskSpread, Is.Zero);
            Assert.That(finding.RawEvidence.IndependentTemporalProximity, Is.Zero);
            Assert.That(finding.RawEvidence.IndependentTaskPairs, Is.Empty);
        });
    }

    [Test]
    public void HugeEpochsAndTimezoneTokensUseExactIntegerEndpoints()
    {
        TaskKey one = new("issue", BigInteger.One);
        TaskKey two = new("issue", new BigInteger(2));
        string firstId = Id(1);
        string secondId = Id(2);
        var files = new[]
        {
            new LogicalFile("X.cs", [], [Event(firstId), Event(secondId)]),
        };
        var commits = new[]
        {
            Commit(firstId, "1000000000000000000000000000000", "+1414", one, "#001"),
            Commit(secondId, "1000000000000000000000000000000", "-1200", two, "#2"),
        };

        HistoryBottleneckFinding finding = Score(files, commits).GetFindings().Single();
        BottleneckTaskPair pair = finding.RawEvidence.IndependentTaskPairs.Single();

        Assert.Multiple(() =>
        {
            Assert.That(pair.FirstInterval.StartEpochSecond, Is.EqualTo(BigInteger.Parse("1000000000000000000000000000000")));
            Assert.That(pair.SecondInterval.StartEpochSecond, Is.EqualTo(BigInteger.Parse("1000000000000000000000000000000")));
            Assert.That(pair.GapSeconds, Is.EqualTo(BigInteger.Zero));
            Assert.That(pair.DaysBetween, Is.EqualTo(BigInteger.Zero));
            Assert.That(pair.TemporalProximity, Is.EqualTo(1.000000000m));
        });
    }

    [Test]
    public void NinetyThousandSecondGapRoundsUpToTwoDays()
    {
        TaskKey one = new("issue", BigInteger.One);
        TaskKey two = new("issue", new BigInteger(2));
        string firstId = Id(1);
        string secondId = Id(2);
        var files = new[] { new LogicalFile("X.cs", [], [Event(firstId), Event(secondId)]) };
        var commits = new[] { Commit(firstId, "0", "+0000", one, "#1"), Commit(secondId, "90000", "+0000", two, "#2") };

        BottleneckTaskPair pair = Score(files, commits).GetFindings().Single().RawEvidence.IndependentTaskPairs.Single();

        Assert.Multiple(() =>
        {
            Assert.That(pair.DaysBetween, Is.EqualTo(new BigInteger(2)));
            Assert.That(pair.TemporalProximity, Is.EqualTo(0.333333333m));
        });
    }

    [TestCase(100)]
    [TestCase(500)]
    [TestCase(1000)]
    public void IndexedTaskPairEvidence_ScalesWithSparsePostingsAndRequiredEvidence(int taskCount)
    {
        CommitEvidence[] fileCommits = Enumerable.Range(1, taskCount)
            .Select(task => Commit(
                Id(task),
                task.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "+0000",
                new TaskKey("issue", new BigInteger(task)),
                $"#{task}"))
            .ToArray();

        HistoryBottleneckScorer.TaskPairEvidenceBuild evidence =
            HistoryBottleneckScorer.BuildTaskPairEvidence(fileCommits, captureWork: true);
        HistoryBottleneckScorer.TaskPairEvidenceWork work = evidence.Work
            ?? throw new AssertionException("The focused work-count request did not return counters.");
        long candidatePairCount = (long)taskCount * (taskCount - 1) / 2;
        long legacyFullHistoryEntries = checked(2L * taskCount * candidatePairCount);
        TestContext.Out.WriteLine(
            $"task_occurrence_work sparse T={taskCount}; indexed={work.IndexedTaskOccurrences}; " +
            $"pair_entries={work.PairOccurrenceEntriesExamined}; ids={work.ExclusiveCommitIdRecords}; " +
            $"provenance={work.ProvenanceRecords}; legacy_full_scan_entries={legacyFullHistoryEntries}");

        Assert.Multiple(() =>
        {
            Assert.That(evidence.TaskKeys, Has.Length.EqualTo(taskCount));
            Assert.That(evidence.Pairs, Has.Count.EqualTo(candidatePairCount));
            Assert.That(work.IndexedTaskOccurrences, Is.EqualTo(taskCount));
            Assert.That(work.PairOccurrenceEntriesExamined, Is.EqualTo((long)taskCount * (taskCount - 1)));
            Assert.That(work.ExclusiveCommitIdRecords, Is.EqualTo((long)taskCount * (taskCount - 1)));
            Assert.That(work.ProvenanceRecords, Is.EqualTo((long)taskCount * (taskCount - 1)));
            Assert.That(legacyFullHistoryEntries / work.PairOccurrenceEntriesExamined, Is.EqualTo(taskCount));
        });
    }

    [Test]
    public void IndexedTaskPairEvidence_ExcludesDenseCoLabelledCommits()
    {
        TaskKey[] keys = Enumerable.Range(1, 6)
            .Select(static task => new TaskKey("issue", new BigInteger(task)))
            .ToArray();
        object[] taskParts = keys.SelectMany(static key => new object[] { key, $"#{key.Id}" }).ToArray();
        CommitEvidence[] fileCommits = Enumerable.Range(1, 8)
            .Select(commit => Commit(Id(commit), commit.ToString(), "+0000", taskParts))
            .ToArray();

        HistoryBottleneckScorer.TaskPairEvidenceBuild evidence =
            HistoryBottleneckScorer.BuildTaskPairEvidence(fileCommits, captureWork: true);
        HistoryBottleneckScorer.TaskPairEvidenceWork work = evidence.Work
            ?? throw new AssertionException("The focused work-count request did not return counters.");

        Assert.Multiple(() =>
        {
            Assert.That(work.IndexedTaskOccurrences, Is.EqualTo(48));
            Assert.That(work.PairOccurrenceEntriesExamined, Is.EqualTo(240));
            Assert.That(evidence.Pairs, Is.Empty);
            Assert.That(work.ExclusiveCommitIdRecords, Is.Zero);
            Assert.That(work.ProvenanceRecords, Is.Zero);
        });
    }

    [Test]
    public void IndexedTaskPairEvidence_MatchesCatalogOccurrenceWorkForOverlapShapes()
    {
        string repositoryRoot = new ArchitectureRepositoryRootResolver().Resolve();
        BenchmarkHistoryWorkloadInput[] inputs = HistoryBottleneckScorerBenchmarkHarness
            .ReadTaskOccurrenceWorkloads(repositoryRoot)
            .Where(static input => input.Family == "task_commit_occurrences_overlapping")
            .ToArray();

        Assert.That(inputs, Has.Length.EqualTo(3));
        foreach (BenchmarkHistoryWorkloadInput input in inputs)
        {
            HistoryBottleneckScorerBenchmarkHarness.ScorerFixture fixture =
                HistoryBottleneckScorerBenchmarkHarness.CreateFixture(input);
            HistoryBottleneckScorer.TaskPairEvidenceBuild evidence =
                HistoryBottleneckScorer.BuildTaskPairEvidence(fixture.Commits, captureWork: true);
            HistoryBottleneckScorer.TaskPairEvidenceWork work = evidence.Work
                ?? throw new AssertionException("The focused work-count request did not return counters.");
            long postingLengthUpperBound = checked(2L * (fixture.TaskKeys.Count - 1) * fixture.TaskKeyCommitOccurrences);
            TestContext.Out.WriteLine(
                $"task_occurrence_work workload={input.WorkloadId}; indexed={work.IndexedTaskOccurrences}; " +
                $"pair_entries={work.PairOccurrenceEntriesExamined}; ids={work.ExclusiveCommitIdRecords}; " +
                $"provenance={work.ProvenanceRecords}; posting_upper_bound={postingLengthUpperBound}");

            Assert.Multiple(() =>
            {
                Assert.That(evidence.TaskKeys, Is.EqualTo(fixture.TaskKeys), input.WorkloadId);
                Assert.That(work.IndexedTaskOccurrences, Is.EqualTo(fixture.TaskKeyCommitOccurrences), input.WorkloadId);
                Assert.That(work.PairOccurrenceEntriesExamined, Is.LessThanOrEqualTo(postingLengthUpperBound), input.WorkloadId);
                Assert.That(work.ExclusiveCommitIdRecords, Is.EqualTo(evidence.Pairs.Sum(static pair =>
                    pair.FirstExclusiveCommitIds.Count + pair.SecondExclusiveCommitIds.Count)), input.WorkloadId);
                Assert.That(work.ProvenanceRecords, Is.EqualTo(evidence.Pairs.Sum(static pair =>
                    pair.FirstProvenance.Count + pair.SecondProvenance.Count)), input.WorkloadId);
            });
        }
    }

    [Test]
    public void IndexedPairEvidence_MatchesLegacyFiltersForShuffledAliasesAndSharedCommits()
    {
        TaskKey one = new("issue", BigInteger.One);
        TaskKey two = new("issue", new BigInteger(2));
        TaskKey three = new("issue", new BigInteger(3));
        string baseEpoch = "1000000000000000000000000000000";
        CommitEvidence[] inputCommits =
        [
            Commit(Id(4), (BigInteger.Parse(baseEpoch) + 300_000).ToString(), "+0000", two, "#2", three, "#003"),
            Commit(Id(2), (BigInteger.Parse(baseEpoch) + 86_400).ToString(), "+0000", two, "#0002"),
            Commit(Id(5), (BigInteger.Parse(baseEpoch) + 100).ToString(), "+0000", three, "#3"),
            Commit(Id(3), (BigInteger.Parse(baseEpoch) + 172_800).ToString(), "+0000", one, "#1", two, "#2"),
            Commit(Id(1), baseEpoch, "+0000", one, "#001", one, "#1"),
        ];
        CommitEvidence[] canonicalFileCommits = inputCommits
            .OrderBy(static evidence => evidence, Comparer<CommitEvidence>.Create(CommitEvidence.CompareCanonical))
            .ToArray();
        TaskKey[] taskKeys = inputCommits.SelectMany(static evidence => evidence.TaskKeys).Distinct().Order().ToArray();
        string[] legacyPairs = LegacyPairSnapshots(taskKeys, canonicalFileCommits).ToArray();

        HistoryBottleneckScorer.TaskPairEvidenceBuild indexed =
            HistoryBottleneckScorer.BuildTaskPairEvidence(canonicalFileCommits, captureWork: true);
        string[] indexedPairs = indexed.Pairs.Select(DescribePair).ToArray();
        string[] shuffledEvents = [Id(3), Id(1), Id(5), Id(4), Id(2)];
        LogicalFile file = new("X.cs", [], shuffledEvents.Select(Event).ToArray());
        HistoryBottleneckAnalysis analysis = Score([file], inputCommits.Reverse().ToArray());
        HistoryBottleneckFinding finding = analysis.GetFindings().Single();

        Assert.Multiple(() =>
        {
            Assert.That(indexed.TaskKeys, Is.EqualTo(taskKeys));
            Assert.That(indexedPairs, Is.EqualTo(legacyPairs));
            Assert.That(finding.RawEvidence.IndependentTaskPairs.Select(DescribePair), Is.EqualTo(legacyPairs));
            Assert.That(finding.RawEvidence.IndependentTaskSpread, Is.EqualTo(3));
            Assert.That(finding.RawEvidence.IndependentTemporalProximity, Is.EqualTo(1.000000000m));
            Assert.That(finding.Score, Is.EqualTo(0.700000000m));
            Assert.That(finding.RawEvidence.IndependentTaskPairs[0].FirstProvenance, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void ThresholdCannotChangeG0DerivedCentralityOrBottleneckScore()
    {
        string a1 = Id(1);
        string a2 = Id(2);
        string b1 = Id(3);
        string b2 = Id(4);
        string c1 = Id(5);
        string c2 = Id(6);
        var files = new[]
        {
            new LogicalFile("A.cs", [], [Event(a1), Event(a2), Event(b1), Event(c1)]),
            new LogicalFile("B.cs", [], [Event(a1), Event(a2), Event(b1), Event(b2)]),
            new LogicalFile("C.cs", [], [Event(c1), Event(c2), Event(b1), Event(b2)]),
        };
        var commits = new[]
        {
            Commit(a1, "1", "+0000"), Commit(a2, "2", "+0000"), Commit(b1, "3", "+0000"),
            Commit(b2, "4", "+0000"), Commit(c1, "5", "+0000"), Commit(c2, "6", "+0000"),
        };
        HistoryBottleneckAnalysis low = Score(files, commits, threshold: 0m);
        HistoryBottleneckAnalysis high = Score(files, commits, threshold: 1m);

        Assert.That(
            high.GetFindings().Select(DescribeFinding),
            Is.EqualTo(low.GetFindings().Select(DescribeFinding)));
    }

    [Test]
    public void JsonExposesBottleneckPairsIntervalsProvenanceAndWeights()
    {
        using GitTestRepository repository = GitTestRepository.Create();
        repository.Write("X.cs", "one\n");
        string first = repository.Commit("base");
        repository.Write("X.cs", "two\n");
        repository.Commit("first #1");
        repository.Write("X.cs", "three\n");
        string last = repository.Commit("second #2");

        string json = HistoryIngestionJsonWriter.Write(HistoryIngestionFixture.Succeed(repository, first, last));

        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("\"bottleneckGroups\""));
            Assert.That(json, Does.Contain("\"independentTaskPairs\""));
            Assert.That(json, Does.Contain("\"firstInterval\""));
            Assert.That(json, Does.Contain("\"gapSeconds\""));
            Assert.That(json, Does.Contain("\"firstProvenance\""));
            Assert.That(json, Does.Contain("\"pathnameReuseMayConflateGenerations\": true"));
        });
    }

    private static HistoryBottleneckAnalysis Score(
        IReadOnlyList<LogicalFile> files,
        IReadOnlyList<CommitEvidence> commits,
        decimal? threshold = null)
    {
        var configuration = new HistoryAnalysisConfiguration
        {
            Thresholds = new HistoryAnalysisThresholds { CoChangeSignificance = threshold },
        };
        CoChangeGraph graph = new CoChangeGraphBuilder(configuration).Build(files, commits, []);
        var result = new HistoryIngestionResult
        {
            ObjectFormatName = "sha1",
            AuthoredFrom = "from",
            AuthoredTo = "to",
            ResolvedFrom = "from",
            ResolvedTo = "to",
            Commits = commits,
            ExcludedMergeCount = 0,
            RenameCandidates = [],
            RenameComponents = [],
            LogicalFiles = files,
            CoChangeGraph = graph,
            BottleneckAnalysis = new HistoryBottleneckAnalysis([]),
            OcpAnalysis = new HistoryOcpAnalysis([]),
        };
        return HistoryBottleneckScorer.Score(result, configuration);
    }

    private static CommitEvidence Commit(string id, string epoch, string timezone, params object[] taskParts)
    {
        var tasks = new List<TaskKey>();
        var matches = new List<TaskKeyMatch>();
        for (int index = 0; index < taskParts.Length; index += 2)
        {
            TaskKey key = (TaskKey)taskParts[index];
            string spelling = (string)taskParts[index + 1];
            tasks.Add(key);
            matches.Add(new TaskKeyMatch("issue", key, index, index + spelling.Length, spelling));
        }

        byte[] header = Encoding.UTF8.GetBytes($"Fixture <fixture@example.com> {epoch} {timezone}");
        GitIdentityHeader identity = GitIdentityHeader.Parse("author", header, id);
        var commit = new GitCommit(ParseId(id), default, [], identity, identity, [], []);
        return new CommitEvidence(commit, "fixture@example.com", matches, tasks);
    }

    private static FileEvent Event(string id) => new(id, FileEventKind.Modify, LineCountStatus.Text, 0, 0, null, null);

    private static string Id(int sequence)
    {
        byte[] bytes = new byte[20];
        BinaryPrimitives.WriteInt32BigEndian(bytes, sequence);
        return GitObjectId.FromBytes(bytes).Hex;
    }

    private static GitObjectId ParseId(string id)
    {
        Assert.That(GitObjectId.TryParseHex(id, 20, out GitObjectId objectId), Is.True);
        return objectId;
    }

    private static string DescribeFinding(HistoryBottleneckFinding finding)
        => $"{finding.CanonicalPath}:{finding.Components.Degree:F9}:{finding.Components.Centrality:F9}:{finding.Score:F9}";

    private static IEnumerable<string> LegacyPairSnapshots(
        IReadOnlyList<TaskKey> taskKeys,
        IReadOnlyList<CommitEvidence> fileCommits)
    {
        for (int first = 0; first < taskKeys.Count; first++)
        {
            for (int second = first + 1; second < taskKeys.Count; second++)
            {
                TaskKey firstKey = taskKeys[first];
                TaskKey secondKey = taskKeys[second];
                CommitEvidence[] firstExclusive = fileCommits
                    .Where(commit => commit.TaskKeys.Contains(firstKey) && !commit.TaskKeys.Contains(secondKey))
                    .ToArray();
                CommitEvidence[] secondExclusive = fileCommits
                    .Where(commit => commit.TaskKeys.Contains(secondKey) && !commit.TaskKeys.Contains(firstKey))
                    .ToArray();
                if (firstExclusive.Length > 0 && secondExclusive.Length > 0)
                    yield return DescribeLegacyPair(firstKey, secondKey, firstExclusive, secondExclusive);
            }
        }
    }

    private static string DescribeLegacyPair(
        TaskKey first,
        TaskKey second,
        IReadOnlyList<CommitEvidence> firstExclusive,
        IReadOnlyList<CommitEvidence> secondExclusive)
    {
        BigInteger firstStart = firstExclusive.Min(static evidence => evidence.Commit.CommitterEpochSecond);
        BigInteger firstEnd = firstExclusive.Max(static evidence => evidence.Commit.CommitterEpochSecond);
        BigInteger secondStart = secondExclusive.Min(static evidence => evidence.Commit.CommitterEpochSecond);
        BigInteger secondEnd = secondExclusive.Max(static evidence => evidence.Commit.CommitterEpochSecond);
        (BigInteger Start, BigInteger End) earlier = (firstStart, firstEnd);
        (BigInteger Start, BigInteger End) later = (secondStart, secondEnd);
        if (CompareIntervals(earlier, later) > 0)
            (earlier, later) = (later, earlier);

        BigInteger gap = later.Start - earlier.End;
        BigInteger days = gap <= BigInteger.Zero ? BigInteger.Zero : (gap + 86_399) / 86_400;
        decimal temporal = QuantizedRatio(BigInteger.One, BigInteger.One + days);
        string firstIds = string.Join(",", firstExclusive.Select(static evidence => evidence.Commit.Id.Hex));
        string secondIds = string.Join(",", secondExclusive.Select(static evidence => evidence.Commit.Id.Hex));
        string firstProvenance = string.Join(";", firstExclusive.SelectMany(evidence => evidence.TaskKeyMatches
            .Where(match => match.Key.Equals(first))
            .Select(match => DescribeProvenance(evidence.Commit.Id.Hex, match))));
        string secondProvenance = string.Join(";", secondExclusive.SelectMany(evidence => evidence.TaskKeyMatches
            .Where(match => match.Key.Equals(second))
            .Select(match => DescribeProvenance(evidence.Commit.Id.Hex, match))));
        return string.Join("|", first, second, firstIds, secondIds, firstProvenance, secondProvenance,
            firstStart, firstEnd, secondStart, secondEnd, gap, days, temporal.ToString("F9", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string DescribePair(BottleneckTaskPair pair)
        => string.Join("|", pair.First, pair.Second,
            string.Join(",", pair.FirstExclusiveCommitIds),
            string.Join(",", pair.SecondExclusiveCommitIds),
            string.Join(";", pair.FirstProvenance.Select(record => DescribeProvenance(record.CommitId, record.Match))),
            string.Join(";", pair.SecondProvenance.Select(record => DescribeProvenance(record.CommitId, record.Match))),
            pair.FirstInterval.StartEpochSecond,
            pair.FirstInterval.EndEpochSecond,
            pair.SecondInterval.StartEpochSecond,
            pair.SecondInterval.EndEpochSecond,
            pair.GapSeconds,
            pair.DaysBetween,
            pair.TemporalProximity.ToString("F9", System.Globalization.CultureInfo.InvariantCulture));

    private static string DescribeProvenance(string commitId, TaskKeyMatch match)
        => $"{commitId}:{match.ExtractorId}:{match.Key}:{match.SpanStart}:{match.SpanEnd}:{match.MatchedText}";

    private static int CompareIntervals((BigInteger Start, BigInteger End) left, (BigInteger Start, BigInteger End) right)
    {
        int byStart = left.Start.CompareTo(right.Start);
        return byStart != 0 ? byStart : left.End.CompareTo(right.End);
    }

    private static decimal QuantizedRatio(BigInteger value, BigInteger maximum)
    {
        const decimal scale = 1_000_000_000m;
        BigInteger quotient = BigInteger.DivRem(value * 1_000_000_000, maximum, out BigInteger remainder);
        int comparison = (remainder * 2).CompareTo(maximum);
        if (comparison > 0 || (comparison == 0 && !quotient.IsEven))
            quotient++;
        return (decimal)quotient / scale;
    }
}
