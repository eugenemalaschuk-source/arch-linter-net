using System.Reflection;
using ArchLinterNet.Core.Contracts;
using ArchLinterNet.Core.Contracts.Families;
using ArchLinterNet.Core.Contracts.PolicyImports;
using ArchLinterNet.Core.Model;
using ArchLinterNet.Core.Profiling;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
        Dictionary<string, ArchitecturePolicySourceLocation> unboundNodes = CreateUnboundNodeSnapshot(
            document.Provenance.Nodes);
        ContractMetadataOwner[] owners = ContractMetadataOwners(document).ToArray();
        Dictionary<string, ArchitecturePolicySourceLocation> expectedNodes = CreateLinearReferenceSnapshot(
            unboundNodes,
            owners);
        string[] ownerPaths = owners.Select(owner => owner.EffectivePath).ToArray();
        int expectedOwnedNodeVisits = CountOwnedNodes(unboundNodes.Keys, ownerPaths);
        int nodeCount = unboundNodes.Count;

        BenchmarkWorkObserver observer = new();
        var rebound = new ArchitecturePolicyProvenanceIndex(
            document.Provenance.Sources,
            unboundNodes,
            document.Provenance.SourceContentIdentities,
            observer);
        rebound.Bind(document);

        Assert.Multiple(() =>
        {
            Assert.That(rebound.Nodes.Keys, Is.EqualTo(expectedNodes.Keys),
                "Binding must preserve the provenance node encounter order.");
            Assert.That(rebound.Nodes.ToArray(), Is.EqualTo(expectedNodes.ToArray()),
                "Binding must match the independent linear reference for every provenance field.");
            Assert.That(observer.ContractMetadataIndexPathScans, Is.EqualTo(nodeCount));
            Assert.That(observer.ContractMetadataOwnerBucketLookups, Is.EqualTo(ownerPaths.Length));
            Assert.That(observer.ContractMetadataNodeVisits, Is.EqualTo(expectedOwnedNodeVisits));
            Assert.That(
                observer.ContractMetadataIndexPathScans
                + observer.ContractMetadataOwnerBucketLookups
                + observer.ContractMetadataNodeVisits,
                Is.EqualTo(nodeCount + ownerPaths.Length + expectedOwnedNodeVisits));
        });
    }

    [Test]
    public void Bind_MatchesLinearReferenceForImportedFallbackIds()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"provenance-owner-import-{Guid.NewGuid():N}");
        string rootPath = Path.Combine(directory, "architecture", "root.yml");
        string fragmentPath = Path.Combine(directory, "architecture", "parts", "rules.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(rootPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(fragmentPath)!);
        try
        {
            File.WriteAllText(rootPath, """
                version: 1
                name: Root
                imports:
                  - parts/rules.yml
                analysis:
                  target_assemblies: [App]
                layers:
                  application:
                    namespace: App.Application
                  domain:
                    namespace: App.Domain
                contracts:
                  strict:
                    - name: Root fallback rule
                      source: application
                      forbidden: [domain]
                """);
            File.WriteAllText(fragmentPath, """
                contracts:
                  strict:
                    - name: Imported fallback rule
                      source: application
                      forbidden: [domain]
                """);

            ArchitectureContractDocument document = new ArchitecturePolicyDocumentLoader().Load(rootPath);
            Dictionary<string, ArchitecturePolicySourceLocation> unboundNodes = CreateUnboundNodeSnapshot(
                document.Provenance.Nodes);
            ContractMetadataOwner[] owners = ContractMetadataOwners(document).ToArray();
            Dictionary<string, ArchitecturePolicySourceLocation> expectedNodes = CreateLinearReferenceSnapshot(
                unboundNodes,
                owners);
            var rebound = new ArchitecturePolicyProvenanceIndex(
                document.Provenance.Sources,
                unboundNodes,
                document.Provenance.SourceContentIdentities);

            rebound.Bind(document);

            ArchitectureDependencyContract rootContract = document.Contracts.Strict[0];
            ArchitectureDependencyContract fragmentContract = document.Contracts.Strict[1];
            ArchitecturePolicySourceLocation rootLocation = rebound.Nodes["/contracts/strict/0"];
            ArchitecturePolicySourceLocation fragmentLocation = rebound.Nodes["/contracts/strict/1"];
            string[] expectedImportChain = ["architecture/root.yml", "architecture/parts/rules.yml"];
            Assert.Multiple(() =>
            {
                Assert.That(rebound.Nodes.ToArray(), Is.EqualTo(expectedNodes.ToArray()),
                    "Imported provenance must match the independent linear reference for every node field.");
                Assert.That(rootContract.Id, Is.EqualTo("root-fallback-rule"));
                Assert.That(fragmentContract.Id, Is.EqualTo("imported-fallback-rule"));
                Assert.That(rootLocation.ContractFamily, Is.EqualTo("dependency"));
                Assert.That(rootLocation.ContractId, Is.EqualTo("root-fallback-rule"));
                Assert.That(rootLocation.Role, Is.EqualTo(ArchitecturePolicyDocumentRole.Root));
                Assert.That(fragmentLocation.ContractFamily, Is.EqualTo("dependency"));
                Assert.That(fragmentLocation.ContractId, Is.EqualTo("imported-fallback-rule"));
                Assert.That(fragmentLocation.Role, Is.EqualTo(ArchitecturePolicyDocumentRole.Fragment));
                Assert.That(fragmentLocation.SourcePath, Is.EqualTo("architecture/parts/rules.yml"));
                Assert.That(fragmentLocation.Source.ImportChain,
                    Is.EqualTo(expectedImportChain));
                Assert.That(rootLocation.EncounterOrdinal, Is.LessThan(fragmentLocation.EncounterOrdinal));
            });
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Test]
    public void ContractMetadataFullMapTraversal_IsConfinedToBucketBuild()
    {
        string sourcePath = Path.Combine(
            RepositoryRoot(),
            "src",
            "ArchLinterNet.Core",
            "Contracts",
            "ArchitecturePolicyProvenanceIndex.cs");
        CompilationUnitSyntax source = CSharpSyntaxTree.ParseText(File.ReadAllText(sourcePath))
            .GetCompilationUnitRoot();
        MemberAccessExpressionSyntax[] directKeyAccesses = source.DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>()
            .Where(access => access.Expression.DescendantNodesAndSelf()
                    .OfType<IdentifierNameSyntax>()
                    .Any(identifier => identifier.Identifier.ValueText == "_nodes")
                && (access.Name.Identifier.ValueText is "Keys" or "Values"))
            .ToArray();
        string[] fullMapForEachMethods = source.DescendantNodes()
            .OfType<ForEachStatementSyntax>()
            .Where(loop => loop.Expression.DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(identifier => identifier.Identifier.ValueText == "_nodes"))
            .Select(loop => loop.Ancestors().OfType<MethodDeclarationSyntax>().First().Identifier.ValueText)
            .ToArray();
        string[] expectedFullMapForEachMethods = ["BuildContractMetadataOwnerBuckets"];

        Assert.Multiple(() =>
        {
            Assert.That(directKeyAccesses, Has.Length.EqualTo(1),
                "The node map's Keys/Values must only be traversed by the instrumented boundary.");
            Assert.That(directKeyAccesses.Single().Ancestors().OfType<MethodDeclarationSyntax>().First()
                    .Identifier.ValueText,
                Is.EqualTo("BuildContractMetadataOwnerBuckets"));
            Assert.That(fullMapForEachMethods, Is.EqualTo(expectedFullMapForEachMethods),
                "A full-map foreach outside the instrumented boundary could reintroduce a per-contract scan.");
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

    private static Dictionary<string, ArchitecturePolicySourceLocation> CreateUnboundNodeSnapshot(
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> sourceNodes)
    {
        Dictionary<string, ArchitecturePolicySourceLocation> result = new(StringComparer.Ordinal);
        foreach ((string path, ArchitecturePolicySourceLocation location) in sourceNodes)
        {
            result.Add(path, location with { ContractFamily = null, ContractId = null });
        }

        return result;
    }

    private static ContractMetadataOwner[] ContractMetadataOwners(ArchitectureContractDocument document)
    {
        Dictionary<object, string> familyByContract = new(ReferenceEqualityComparer.Instance);
        foreach (ArchitectureContractFamilyBinding binding in ArchitectureContractFamilyBindings.All)
        {
            foreach (IArchitectureContract contract in binding.Strict(document.Contracts)
                         .Concat(binding.Audit(document.Contracts)))
            {
                familyByContract[contract] = binding.FamilyId;
            }
        }

        List<ContractMetadataOwner> result = new();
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
                if (value is IArchitectureContract contract)
                {
                    string effectivePath = ArchitecturePolicyProvenancePath.AppendIndex(
                        ArchitecturePolicyProvenancePath.AppendProperty(
                            ArchitecturePolicyProvenancePath.Property("contracts"), group),
                        index);
                    result.Add(new ContractMetadataOwner(
                        effectivePath,
                        contract,
                        familyByContract.GetValueOrDefault(contract, group)));
                }

                index++;
            }
        }

        return result.ToArray();
    }

    private static Dictionary<string, ArchitecturePolicySourceLocation> CreateLinearReferenceSnapshot(
        IReadOnlyDictionary<string, ArchitecturePolicySourceLocation> sourceNodes,
        IEnumerable<ContractMetadataOwner> owners)
    {
        Dictionary<string, ArchitecturePolicySourceLocation> expected = new(sourceNodes, StringComparer.Ordinal);
        foreach (ContractMetadataOwner owner in owners)
        {
            foreach (string path in expected.Keys.ToArray())
            {
                if (IsSameOrDescendant(path, owner.EffectivePath))
                {
                    expected[path] = expected[path] with
                    {
                        ContractFamily = owner.Family,
                        ContractId = owner.Contract.Id
                    };
                }
            }
        }

        return expected;
    }

    private static int CountOwnedNodes(IEnumerable<string> paths, IEnumerable<string> ownerPaths)
    {
        string[] materializedPaths = paths.ToArray();
        return ownerPaths.Sum(owner => materializedPaths.Count(path =>
            IsSameOrDescendant(path, owner)));
    }

    private static bool IsSameOrDescendant(string path, string ownerPath)
    {
        return string.Equals(path, ownerPath, StringComparison.Ordinal)
            || path.StartsWith(ownerPath + "/", StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ArchLinterNet.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find repository root.");
    }

    private sealed record ContractMetadataOwner(
        string EffectivePath,
        IArchitectureContract Contract,
        string Family);
}
