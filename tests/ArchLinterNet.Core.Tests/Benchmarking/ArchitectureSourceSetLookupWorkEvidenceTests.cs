using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Model;
using NUnit.Framework;

namespace ArchLinterNet.Core.Tests.Benchmarking;

[TestFixture]
public sealed class ArchitectureSourceSetLookupWorkEvidenceTests
{
    private const int ExplicitMemberCount = 8;

    private static readonly string[] _globs =
    [
        "Acme.Layer.*",
        "Acme.*.*",
        "Acme.Layer.Node0001",
        "Acme.*.Node0002",
    ];

    [TestCase(32)]
    [TestCase(128)]
    [TestCase(512)]
    public void LayerSourceSetLookupWork_PreparesReusableLookupDataOnce(int layerCount)
    {
        ArchitectureContractDocument document = CreateDocument(layerCount);
        string[] universe = document.Layers.Keys.ToArray();
        string[] members = universe[^ExplicitMemberCount..];
        ArchitectureSourceSetLookupWork work = new();

        ArchitectureSourceSetExpander.SourceSetResolver resolver = new(document, work: work);
        ArchitectureSourceSetResolution resolution = resolver.Resolutions.Single();
        string[] expectedSources = universe.OrderBy(source => source, StringComparer.Ordinal).ToArray();
        long expectedScannedEntries = layerCount <= 32
            ? Enumerable.Range(layerCount - ExplicitMemberCount + 1, ExplicitMemberCount).Sum(static index => (long)index)
            : 0;
        long expectedIndexedEntries = layerCount <= 32 ? 0 : layerCount;
        long expectedMembershipProbes = layerCount <= 32 ? 0 : ExplicitMemberCount;

        Assert.Multiple(() =>
        {
            Assert.That(resolution.ResolvedSources, Is.EqualTo(expectedSources));
            Assert.That(members.All(member => resolver.SelectorFor("layers", member) == member), Is.True);
            Assert.That(expectedSources.Except(members, StringComparer.Ordinal)
                .All(source => resolver.SelectorFor("layers", source) == _globs[0]), Is.True);
            Assert.That(work.NamespaceGlobCandidateChecks, Is.EqualTo((long)layerCount * _globs.Length));
            Assert.That(work.NamespaceGlobParses, Is.EqualTo(_globs.Length));
            Assert.That(work.ExplicitMemberMembershipQueries, Is.EqualTo(ExplicitMemberCount));
            Assert.That(work.ExplicitMemberMembershipProbes, Is.EqualTo(expectedMembershipProbes));
            Assert.That(work.ExplicitMemberUniverseEntriesScanned, Is.EqualTo(expectedScannedEntries));
            Assert.That(work.ExplicitMemberUniverseEntriesIndexed, Is.EqualTo(expectedIndexedEntries));
            Assert.That(work.LayerUniverseMaterializations, Is.EqualTo(1));
            Assert.That(work.LayerUniverseEntriesMaterialized, Is.EqualTo(layerCount));
        });
    }

    [Test]
    public void EmptyNamespaceUniverseFailsBeforePatternParsing()
    {
        ArchitectureContractDocument document = new()
        {
            SourceSets = new Dictionary<string, ArchitectureSourceSet>(StringComparer.Ordinal)
            {
                ["empty"] = new()
                {
                    Kind = ArchitectureSourceSetKind.Layer,
                    Globs = ["Acme.Layer.**"],
                },
            },
        };
        ArchitectureSourceSetLookupWork work = new();

        ArchitectureSourceSetExpander.SourceSetResolver? resolver = null;
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            resolver = new ArchitectureSourceSetExpander.SourceSetResolver(document, work: work))!;

        Assert.Multiple(() =>
        {
            Assert.That(exception.Message, Does.Contain("'layers' is empty"));
            Assert.That(resolver, Is.Null);
            Assert.That(work.NamespaceGlobParses, Is.Zero);
            Assert.That(work.NamespaceGlobCandidateChecks, Is.Zero);
        });
    }

    private static ArchitectureContractDocument CreateDocument(int layerCount)
    {
        Dictionary<string, ArchitectureLayer> layers = new(StringComparer.Ordinal);
        for (int index = 1; index <= layerCount; index++)
        {
            layers.Add($"Acme.Layer.Node{index:D4}", new ArchitectureLayer());
        }

        string[] universe = layers.Keys.ToArray();
        ArchitectureSourceSet sourceSet = new();
        sourceSet.Kind = ArchitectureSourceSetKind.Layer;
        sourceSet.Members = universe[^ExplicitMemberCount..].ToList();
        sourceSet.Globs = _globs.ToList();

        ArchitectureContractDocument document = new()
        {
            Layers = layers
        };
        document.SourceSets = new Dictionary<string, ArchitectureSourceSet>(StringComparer.Ordinal)
        {
            ["layers"] = sourceSet
        };

        return document;
    }
}
