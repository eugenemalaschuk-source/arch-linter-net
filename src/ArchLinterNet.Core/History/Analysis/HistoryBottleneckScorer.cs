using System.Numerics;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.History.Canonical;
using ArchLinterNet.Core.History.Configuration;
using ArchLinterNet.Core.History.Evidence;
using ArchLinterNet.Core.History.Tasks;

namespace ArchLinterNet.Core.History.Analysis;

// Consumes only settled canonical evidence. In particular, it neither reconstructs file lifetime
// identity nor lets Gtheta or edge-normalized values feed a file-level bottleneck score.
internal sealed class HistoryBottleneckScorer
{
    private const decimal Scale = 1_000_000_000m;
    private static readonly BigInteger _integerScale = new(1_000_000_000);

    public static HistoryBottleneckAnalysis Score(HistoryIngestionResult result, HistoryAnalysisConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Score(result.Commits, result.CoChangeGraph, configuration);
    }

    public static HistoryBottleneckAnalysis Score(
        IReadOnlyList<CommitEvidence> commits,
        CoChangeGraph coChangeGraph,
        HistoryAnalysisConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(commits);
        ArgumentNullException.ThrowIfNull(coChangeGraph);
        ArgumentNullException.ThrowIfNull(configuration);

        IReadOnlyDictionary<string, CommitEvidence> commitsById = commits.ToDictionary(
            static evidence => evidence.Commit.Id.Hex,
            StringComparer.Ordinal);
        IReadOnlyDictionary<CoChangeVertex, GraphEvidence> graphEvidence = BuildGraphEvidence(coChangeGraph);
        List<Candidate> candidates = [];
        foreach (CoChangeVertex vertex in coChangeGraph.Vertices)
        {
            candidates.Add(CreateCandidate(vertex, commitsById, graphEvidence[vertex]));
        }

        BottleneckWeights weights = Weights(configuration.Weights.Bottleneck);
        List<HistoryBottleneckCategoryGroup> groups = [];
        foreach (IGrouping<HistoryPathCategory, Candidate> cohort in candidates.GroupBy(static candidate => candidate.Category)
                     .OrderBy(static group => group.Key))
        {
            List<HistoryBottleneckFinding> findings = ScoreCohort(cohort.ToArray(), weights, coChangeGraph);
            findings.Sort(CompareFindings);
            groups.Add(new HistoryBottleneckCategoryGroup(cohort.Key, findings));
        }

        return new HistoryBottleneckAnalysis(groups);
    }

    private static Dictionary<CoChangeVertex, GraphEvidence> BuildGraphEvidence(CoChangeGraph graph)
    {
        Dictionary<CoChangeVertex, GraphEvidenceAccumulator> accumulators = graph.Vertices.ToDictionary(
            static vertex => vertex,
            static _ => new GraphEvidenceAccumulator());
        foreach (CoChangePair edge in graph.BaseEdges)
        {
            AddEdge(accumulators[edge.First], edge, edge.Second);
            AddEdge(accumulators[edge.Second], edge, edge.First);
        }

        return accumulators.ToDictionary(
            static entry => entry.Key,
            static entry => new GraphEvidence(entry.Value.Neighbors.Count, entry.Value.IncidentCommitDegree, entry.Value.IncidentTaskDegree));
    }

    private static void AddEdge(GraphEvidenceAccumulator accumulator, CoChangePair edge, CoChangeVertex neighbor)
    {
        accumulator.Neighbors.Add(neighbor);
        accumulator.IncidentCommitDegree += edge.CommitCoChange;
        accumulator.IncidentTaskDegree += edge.TaskCoChange;
    }

    private static Candidate CreateCandidate(
        CoChangeVertex vertex,
        IReadOnlyDictionary<string, CommitEvidence> commits,
        GraphEvidence graphEvidence)
    {
        List<CommitEvidence> fileCommits = vertex.File.Events
            .Select(fileEvent => commits.TryGetValue(fileEvent.CommitId, out CommitEvidence? evidence)
                ? evidence
                : throw new InvalidOperationException($"Canonical file event references unknown commit '{fileEvent.CommitId}'."))
            .OrderBy(static evidence => evidence, Comparer<CommitEvidence>.Create(CommitEvidence.CompareCanonical))
            .ToList();
        TaskPairEvidenceBuild taskPairEvidence = BuildTaskPairEvidence(fileCommits);
        TaskKey[] taskKeys = taskPairEvidence.TaskKeys;
        string[] authors = fileCommits.Select(static evidence => evidence.CanonicalAuthor).Distinct(StringComparer.Ordinal).ToArray();
        Array.Sort(authors, HistoryScalarValueComparer.Compare);
        List<BottleneckTaskPair> pairs = taskPairEvidence.Pairs;
        HashSet<TaskKey> independentKeys = [];
        foreach (BottleneckTaskPair pair in pairs)
        {
            independentKeys.Add(pair.First);
            independentKeys.Add(pair.Second);
        }

        decimal temporal = pairs.Count == 0 ? 0m : pairs.Max(static pair => pair.TemporalProximity);
        return new Candidate(
            vertex,
            new BottleneckRawEvidence
            {
                IndependentTaskSpread = independentKeys.Count,
                DistinctAuthorCount = authors.Length,
                IndependentTemporalProximity = temporal,
                DistinctNeighborDegree = graphEvidence.DistinctNeighborDegree,
                IncidentCommitDegree = graphEvidence.IncidentCommitDegree,
                IncidentTaskDegree = graphEvidence.IncidentTaskDegree,
                TaskKeys = taskKeys,
                IndependentTaskPairs = pairs,
                CanonicalAuthors = authors,
            });
    }

    internal static TaskPairEvidenceBuild BuildTaskPairEvidence(
        IReadOnlyList<CommitEvidence> fileCommits,
        bool captureWork = false)
    {
        Dictionary<TaskKey, List<TaskOccurrence>> occurrencesByTaskKey = IndexTaskOccurrences(
            fileCommits,
            captureWork,
            out long indexedTaskOccurrences);
        TaskKey[] taskKeys = occurrencesByTaskKey.Keys.Order().ToArray();
        PairEvidenceBuildResult result = BuildPairs(taskKeys, occurrencesByTaskKey, captureWork);
        TaskPairEvidenceWork? work = captureWork
            ? new TaskPairEvidenceWork(
                indexedTaskOccurrences,
                result.PairOccurrenceEntriesExamined,
                result.ExclusiveCommitIdRecords,
                result.ProvenanceRecords)
            : null;
        return new TaskPairEvidenceBuild(taskKeys, result.Pairs, work);
    }

    private static Dictionary<TaskKey, List<TaskOccurrence>> IndexTaskOccurrences(
        IReadOnlyList<CommitEvidence> fileCommits,
        bool captureWork,
        out long indexedTaskOccurrences)
    {
        Dictionary<TaskKey, List<TaskOccurrence>> occurrencesByTaskKey = [];
        indexedTaskOccurrences = 0;
        for (int fileCommitIndex = 0; fileCommitIndex < fileCommits.Count; fileCommitIndex++)
        {
            CommitEvidence evidence = fileCommits[fileCommitIndex];
            AddCommitTaskOccurrences(fileCommitIndex, evidence, occurrencesByTaskKey, captureWork, ref indexedTaskOccurrences);
        }

        return occurrencesByTaskKey;
    }

    private static void AddCommitTaskOccurrences(
        int fileCommitIndex,
        CommitEvidence evidence,
        Dictionary<TaskKey, List<TaskOccurrence>> occurrencesByTaskKey,
        bool captureWork,
        ref long indexedTaskOccurrences)
    {
        foreach (TaskKey key in evidence.TaskKeys)
        {
            if (!occurrencesByTaskKey.TryGetValue(key, out List<TaskOccurrence>? occurrences))
            {
                occurrences = [];
                occurrencesByTaskKey.Add(key, occurrences);
            }

            // TaskKeys are normally canonical and distinct, but the prior Contains-based filter
            // also treated repeats inside one CommitEvidence as one task occurrence.
            if (occurrences.Count > 0 && occurrences[^1].FileCommitIndex == fileCommitIndex)
            {
                continue;
            }

            occurrences.Add(new TaskOccurrence(fileCommitIndex, evidence));
            if (captureWork)
            {
                indexedTaskOccurrences++;
            }
        }
    }

    private static PairEvidenceBuildResult BuildPairs(
        IReadOnlyList<TaskKey> taskKeys,
        IReadOnlyDictionary<TaskKey, List<TaskOccurrence>> occurrencesByTaskKey,
        bool captureWork)
    {
        List<BottleneckTaskPair> pairs = [];
        long pairOccurrenceEntriesExamined = 0;
        long exclusiveCommitIdRecords = 0;
        long provenanceRecords = 0;
        for (int first = 0; first < taskKeys.Count; first++)
        {
            for (int second = first + 1; second < taskKeys.Count; second++)
            {
                TaskKey firstKey = taskKeys[first];
                TaskKey secondKey = taskKeys[second];
                BottleneckTaskPair? pair = BuildIndependentPair(
                    firstKey,
                    secondKey,
                    occurrencesByTaskKey[firstKey],
                    occurrencesByTaskKey[secondKey],
                    captureWork,
                    ref pairOccurrenceEntriesExamined,
                    ref exclusiveCommitIdRecords,
                    ref provenanceRecords);
                if (pair is not null)
                {
                    pairs.Add(pair);
                }
            }
        }

        return new PairEvidenceBuildResult(
            pairs,
            pairOccurrenceEntriesExamined,
            exclusiveCommitIdRecords,
            provenanceRecords);
    }

    private static BottleneckTaskPair? BuildIndependentPair(
        TaskKey firstKey,
        TaskKey secondKey,
        IReadOnlyList<TaskOccurrence> firstOccurrences,
        IReadOnlyList<TaskOccurrence> secondOccurrences,
        bool captureWork,
        ref long pairOccurrenceEntriesExamined,
        ref long exclusiveCommitIdRecords,
        ref long provenanceRecords)
    {
        PairExclusiveOccurrences exclusive = CollectExclusiveOccurrences(
            firstOccurrences,
            secondOccurrences,
            captureWork,
            ref pairOccurrenceEntriesExamined);
        if (!exclusive.HasBothSides)
        {
            return null;
        }

        AppendRemainingOccurrences(firstOccurrences, exclusive.FirstIndex, exclusive.First);
        AppendRemainingOccurrences(secondOccurrences, exclusive.SecondIndex, exclusive.Second);
        BottleneckTaskPair pair = CreatePair(firstKey, secondKey, exclusive.First, exclusive.Second);
        if (captureWork)
        {
            exclusiveCommitIdRecords += pair.FirstExclusiveCommitIds.Count + pair.SecondExclusiveCommitIds.Count;
            provenanceRecords += pair.FirstProvenance.Count + pair.SecondProvenance.Count;
        }

        return pair;
    }

    private static PairExclusiveOccurrences CollectExclusiveOccurrences(
        IReadOnlyList<TaskOccurrence> firstOccurrences,
        IReadOnlyList<TaskOccurrence> secondOccurrences,
        bool captureWork,
        ref long pairOccurrenceEntriesExamined)
    {
        List<CommitEvidence> firstExclusive = [];
        List<CommitEvidence> secondExclusive = [];
        int firstIndex = 0;
        int secondIndex = 0;
        while (firstIndex < firstOccurrences.Count && secondIndex < secondOccurrences.Count)
        {
            if (captureWork)
            {
                pairOccurrenceEntriesExamined += 2;
            }

            TaskOccurrence firstOccurrence = firstOccurrences[firstIndex];
            TaskOccurrence secondOccurrence = secondOccurrences[secondIndex];
            int comparison = firstOccurrence.FileCommitIndex.CompareTo(secondOccurrence.FileCommitIndex);
            if (comparison < 0)
            {
                firstExclusive.Add(firstOccurrence.Evidence);
                firstIndex++;
            }
            else if (comparison > 0)
            {
                secondExclusive.Add(secondOccurrence.Evidence);
                secondIndex++;
            }
            else
            {
                // The same file-commit occurrence carries both keys and establishes neither
                // side's independent evidence for this pair.
                firstIndex++;
                secondIndex++;
            }
        }

        bool hasBothSides = (firstExclusive.Count != 0 || firstIndex < firstOccurrences.Count)
            && (secondExclusive.Count != 0 || secondIndex < secondOccurrences.Count);
        return new PairExclusiveOccurrences(firstExclusive, secondExclusive, firstIndex, secondIndex, hasBothSides);
    }

    private static void AppendRemainingOccurrences(
        IReadOnlyList<TaskOccurrence> occurrences,
        int nextIndex,
        List<CommitEvidence> destination)
    {
        while (nextIndex < occurrences.Count)
        {
            destination.Add(occurrences[nextIndex++].Evidence);
        }
    }

    private static BottleneckTaskPair CreatePair(
        TaskKey first,
        TaskKey second,
        IReadOnlyList<CommitEvidence> firstExclusive,
        IReadOnlyList<CommitEvidence> secondExclusive)
    {
        BottleneckTaskInterval firstInterval = Interval(firstExclusive);
        BottleneckTaskInterval secondInterval = Interval(secondExclusive);
        (BottleneckTaskInterval earlier, BottleneckTaskInterval later) = CompareIntervals(firstInterval, secondInterval) <= 0
            ? (firstInterval, secondInterval)
            : (secondInterval, firstInterval);
        BigInteger gap = later.StartEpochSecond - earlier.EndEpochSecond;
        BigInteger days = gap <= BigInteger.Zero ? BigInteger.Zero : (gap + 86_399) / 86_400;
        return new BottleneckTaskPair
        {
            First = first,
            Second = second,
            FirstExclusiveCommitIds = firstExclusive.Select(static evidence => evidence.Commit.Id.Hex).ToArray(),
            SecondExclusiveCommitIds = secondExclusive.Select(static evidence => evidence.Commit.Id.Hex).ToArray(),
            FirstProvenance = Provenance(firstExclusive, first),
            SecondProvenance = Provenance(secondExclusive, second),
            FirstInterval = firstInterval,
            SecondInterval = secondInterval,
            GapSeconds = gap,
            DaysBetween = days,
            TemporalProximity = QuantizedRatio(BigInteger.One, BigInteger.One + days),
        };
    }

    private static int CompareIntervals(BottleneckTaskInterval left, BottleneckTaskInterval right)
    {
        int byStart = left.StartEpochSecond.CompareTo(right.StartEpochSecond);
        return byStart != 0 ? byStart : left.EndEpochSecond.CompareTo(right.EndEpochSecond);
    }

    private static BottleneckTaskInterval Interval(IReadOnlyList<CommitEvidence> commits)
    {
        BigInteger start = commits.Min(static evidence => evidence.Commit.CommitterEpochSecond);
        BigInteger end = commits.Max(static evidence => evidence.Commit.CommitterEpochSecond);
        return new BottleneckTaskInterval(start, end);
    }

    private static BottleneckTaskProvenance[] Provenance(IReadOnlyList<CommitEvidence> commits, TaskKey key)
        => commits.SelectMany(evidence => evidence.TaskKeyMatches
                .Where(match => match.Key.Equals(key))
                .Select(match => new BottleneckTaskProvenance(evidence.Commit.Id.Hex, match)))
            .ToArray();

    private static List<HistoryBottleneckFinding> ScoreCohort(
        IReadOnlyList<Candidate> candidates,
        BottleneckWeights weights,
        CoChangeGraph graph)
    {
        int maxTasks = candidates.Max(static candidate => candidate.RawEvidence.IndependentTaskSpread);
        int maxAuthors = candidates.Max(static candidate => candidate.RawEvidence.DistinctAuthorCount);
        decimal maxTemporal = candidates.Max(static candidate => candidate.RawEvidence.IndependentTemporalProximity);
        int maxDegree = candidates.Max(static candidate => candidate.RawEvidence.DistinctNeighborDegree);
        int maxIncidentCommit = candidates.Max(static candidate => candidate.RawEvidence.IncidentCommitDegree);
        int maxIncidentTask = candidates.Max(static candidate => candidate.RawEvidence.IncidentTaskDegree);
        List<HistoryBottleneckFinding> findings = [];
        foreach (Candidate candidate in candidates)
        {
            BottleneckRawEvidence raw = candidate.RawEvidence;
            decimal incidentCommit = QuantizedRatio(raw.IncidentCommitDegree, maxIncidentCommit);
            decimal incidentTask = QuantizedRatio(raw.IncidentTaskDegree, maxIncidentTask);
            decimal centrality = Quantize((graph.CommitWeight * incidentCommit) + (graph.TaskWeight * incidentTask));
            BottleneckComponents components = new(
                QuantizedRatio(raw.IndependentTaskSpread, maxTasks),
                QuantizedRatio(raw.DistinctAuthorCount, maxAuthors),
                QuantizedRatio(raw.IndependentTemporalProximity, maxTemporal),
                QuantizedRatio(raw.DistinctNeighborDegree, maxDegree),
                incidentCommit,
                incidentTask,
                centrality);
            decimal score = Quantize(
                (weights.IndependentTask * components.IndependentTask) +
                (weights.Author * components.Author) +
                (weights.Temporal * components.Temporal) +
                (weights.Degree * components.Degree) +
                (weights.Centrality * components.Centrality));
            findings.Add(new HistoryBottleneckFinding(
                candidate.Vertex.CanonicalPath,
                candidate.Vertex.File.Aliases,
                candidate.Category,
                raw,
                components,
                weights,
                score));
        }

        return findings;
    }

    private static BottleneckWeights Weights(HistoryBottleneckWeightProfile profile) => new(
        profile.IndependentTask, profile.Author, profile.Temporal, profile.Degree, profile.Centrality);

    private static decimal QuantizedRatio(int value, int maximum) => QuantizedRatio(new BigInteger(value), new BigInteger(maximum));

    private static decimal QuantizedRatio(decimal value, decimal maximum)
    {
        if (maximum == 0m)
        {
            return 0m;
        }

        return Quantize(value / maximum);
    }

    private static decimal QuantizedRatio(BigInteger value, BigInteger maximum)
    {
        if (maximum.IsZero)
        {
            return 0m;
        }

        BigInteger quotient = BigInteger.DivRem(value * _integerScale, maximum, out BigInteger remainder);
        int comparison = (remainder * 2).CompareTo(maximum);
        if (comparison > 0 || (comparison == 0 && !quotient.IsEven))
        {
            quotient++;
        }

        return (decimal)quotient / Scale;
    }

    private static decimal Quantize(decimal value) => decimal.Round(value, 9, MidpointRounding.ToEven);

    private static int CompareFindings(HistoryBottleneckFinding left, HistoryBottleneckFinding right)
    {
        int byScore = right.Score.CompareTo(left.Score);
        return byScore != 0 ? byScore : HistoryScalarValueComparer.Compare(left.CanonicalPath, right.CanonicalPath);
    }

    private sealed class Candidate(CoChangeVertex vertex, BottleneckRawEvidence rawEvidence)
    {
        public CoChangeVertex Vertex { get; } = vertex;

        public HistoryPathCategory Category => Vertex.Category;

        public BottleneckRawEvidence RawEvidence { get; } = rawEvidence;
    }

    private sealed class GraphEvidenceAccumulator
    {
        public HashSet<CoChangeVertex> Neighbors { get; } = [];

        public int IncidentCommitDegree { get; set; }

        public int IncidentTaskDegree { get; set; }
    }

    private readonly record struct GraphEvidence(int DistinctNeighborDegree, int IncidentCommitDegree, int IncidentTaskDegree);

    private readonly record struct PairEvidenceBuildResult(
        List<BottleneckTaskPair> Pairs,
        long PairOccurrenceEntriesExamined,
        long ExclusiveCommitIdRecords,
        long ProvenanceRecords);

    private readonly record struct PairExclusiveOccurrences(
        List<CommitEvidence> First,
        List<CommitEvidence> Second,
        int FirstIndex,
        int SecondIndex,
        bool HasBothSides);

    private readonly record struct TaskOccurrence(int FileCommitIndex, CommitEvidence Evidence);

    internal sealed record TaskPairEvidenceBuild(
        TaskKey[] TaskKeys,
        List<BottleneckTaskPair> Pairs,
        TaskPairEvidenceWork? Work);

    internal readonly record struct TaskPairEvidenceWork(
        long IndexedTaskOccurrences,
        long PairOccurrenceEntriesExamined,
        long ExclusiveCommitIdRecords,
        long ProvenanceRecords);
}
