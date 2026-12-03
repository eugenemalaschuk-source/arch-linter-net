using System.Reflection;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.PolicyImports;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using ArchLinterNet.Core.Tests.Benchmarking;
using NUnit.Framework;
using YamlDotNet.Serialization;

namespace ArchLinterNet.Core.Tests;

[TestFixture]
public sealed class ArchitecturePolicyProvenanceOwnerIndexTests
{
    [TestCase("/contracts/strict/1", true, "/contracts/strict/1")]
    [TestCase("/contracts/strict/1/id", true, "/contracts/strict/1")]
    [TestCase("/contracts/strict/10/id", true, "/contracts/strict/10")]
    [TestCase("/contracts/group~1name/2/field~0name", true, "/contracts/group~1name/2")]
    [TestCase("/contracts/strict/01/id", false, "")]
    [TestCase("/contracts/strict/1suffix/id", false, "")]
    [TestCase("/contracts/strict/not-an-index/id", false, "")]
    [TestCase("/layers/domain", false, "")]
    public void TryGetContractOwnerPrefix_UsesCompleteEscapedSegments(
        string path,
        bool expectedSuccess,
        string expectedPrefix)
    {
        bool success = ArchitecturePolicyProvenancePath.TryGetContractOwnerPrefix(
            path,
            out ReadOnlySpan<char> prefix);
        string actualPrefix = prefix.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.EqualTo(expectedSuccess));
            Assert.That(actualPrefix, Is.EqualTo(expectedPrefix));
        });
    }

    [TestCase(1, 2)]
    [TestCase(1, 8)]
    [TestCase(1, 32)]
    [TestCase(8, 2)]
    [TestCase(8, 8)]
    [TestCase(8, 32)]
    [TestCase(32, 2)]
    [TestCase(32, 8)]
    [TestCase(32, 32)]
    public void Bind_IndexesContractOwnersWithLinearEntryWork(int requestedContractCount, int projectCount)
    {
        BenchmarkWorkloadDefinition definition = CreateWorkload(requestedContractCount, projectCount);
        using BenchmarkMaterializedFixture fixture = BenchmarkFixtureMaterializer.Materialize(definition);
        ArchitectureContractDocument document = new ArchitecturePolicyDocumentLoader().Load(fixture.PolicyPath);
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> expectedNodes = document.Provenance.Nodes;
        List<string> ownerPaths = ContractOwnerPaths(document);
        int expectedOwnedNodeVisits = CountOwnedNodes(expectedNodes.Keys, ownerPaths);
        int nodeCount = expectedNodes.Count;

        BenchmarkWorkObserver observer = new();
        var rebound = new ArchitecturePolicyProvenanceIndex(
            document.Provenance.Sources,
            expectedNodes,
            document.Provenance.SourceContentIdentities,
            observer);
        rebound.Bind(document);

        Assert.Multiple(() =>
        {
            Assert.That(rebound.Nodes.Keys, Is.EqualTo(expectedNodes.Keys));
            Assert.That(rebound.Nodes.OrderBy(pair => pair.Key).ToArray(),
                Is.EqualTo(expectedNodes.OrderBy(pair => pair.Key).ToArray()));
            Assert.That(observer.ContractMetadataIndexPathScans, Is.EqualTo(nodeCount));
            Assert.That(observer.ContractMetadataOwnerBucketLookups, Is.EqualTo(ownerPaths.Count));
            Assert.That(observer.ContractMetadataNodeVisits, Is.EqualTo(expectedOwnedNodeVisits));
            Assert.That(observer.ContractMetadataPathProbes, Is.Zero);
            Assert.That(
                observer.ContractMetadataIndexPathScans
                + observer.ContractMetadataOwnerBucketLookups
                + observer.ContractMetadataNodeVisits,
                Is.EqualTo(nodeCount + ownerPaths.Count + expectedOwnedNodeVisits));
        });
    }

    [Test]
    public void Bind_ContractAtIndexOneDoesNotCaptureIndexTenAndKeepsEncounterOrder()
    {
        BenchmarkWorkloadDefinition definition = CreateWorkload(contractCount: 11, projectCount: 2);
        using BenchmarkMaterializedFixture fixture = BenchmarkFixtureMaterializer.Materialize(definition);
        ArchitectureContractDocument document = new ArchitecturePolicyDocumentLoader().Load(fixture.PolicyPath);
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> nodes = document.Provenance.Nodes;
        string pathAtOne = "/contracts/strict/1";
        string pathAtTen = "/contracts/strict/10";

        Assert.Multiple(() =>
        {
            Assert.That(nodes[pathAtOne].ContractId, Is.EqualTo(document.Contracts.Strict[1].Id));
            Assert.That(nodes[pathAtTen].ContractId, Is.EqualTo(document.Contracts.Strict[10].Id));
            Assert.That(nodes[pathAtOne].ContractId, Is.Not.EqualTo(nodes[pathAtTen].ContractId));
            Assert.That(nodes[pathAtOne + "/name"].ContractId, Is.EqualTo(document.Contracts.Strict[1].Id));
            Assert.That(nodes[pathAtTen + "/name"].ContractId, Is.EqualTo(document.Contracts.Strict[10].Id));
            Assert.That(nodes[pathAtOne].ContractFamily, Is.EqualTo("dependency"));
            Assert.That(nodes[pathAtTen].ContractFamily, Is.EqualTo("dependency"));
            Assert.That(nodes[pathAtOne].EncounterOrdinal, Is.LessThan(nodes[pathAtTen].EncounterOrdinal));
            Assert.That(Array.IndexOf(nodes.Keys.ToArray(), pathAtOne),
                Is.LessThan(Array.IndexOf(nodes.Keys.ToArray(), pathAtTen)));
        });
    }

    private static BenchmarkWorkloadDefinition CreateWorkload(int contractCount, int projectCount)
    {
        return BenchmarkWorkloadGenerator.Create(
            $"synthetic-provenance-owner-contracts-{contractCount}-projects-{projectCount}",
            BenchmarkTopologyShape.Linear,
            new BenchmarkDimensionSet
            {
                ProjectCount = projectCount,
                TypesPerProject = 1,
                SourceFilesPerProject = 1,
                ReferencesPerProject = 0,
                LayerCount = 2,
                SelectorPredicateTermsPerLayer = 1,
                ContractsPerWorkload = contractCount,
                SourceRootCount = 1
            });
    }

    private static List<string> ContractOwnerPaths(ArchitectureContractDocument document)
    {
        var result = new List<string>();
        foreach (PropertyInfo property in document.Contracts.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            string? group = property.GetCustomAttribute<YamlMemberAttribute>()?.Alias;
            if (group is null || property.GetValue(document.Contracts) is not System.Collections.IEnumerable values)
            {
                continue;
            }

            int index = 0;
            foreach (object? value in values)
            {
                if (value is IArchitectureContract)
                {
                    result.Add(ArchitecturePolicyProvenancePath.AppendIndex(
                        ArchitecturePolicyProvenancePath.AppendProperty(
                            ArchitecturePolicyProvenancePath.Property("contracts"), group),
                        index));
                }

                index++;
            }
        }

        return result;
    }

    private static int CountOwnedNodes(IEnumerable<string> paths, IEnumerable<string> ownerPaths)
    {
        string[] materializedPaths = paths.ToArray();
        return ownerPaths.Sum(owner => materializedPaths.Count(path =>
            ArchitecturePolicyProvenancePath.IsSameOrDescendant(path, owner)));
    }
}
