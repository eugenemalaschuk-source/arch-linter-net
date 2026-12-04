using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace ArchLinterNet.Cli.Commands.Validate.Application;

// Each composition pass reparses the run, but retains the rule array's append order.
internal sealed class SarifRuleRegistry
{
    private readonly Dictionary<string, int> _indexById = new(StringComparer.Ordinal);
    private bool _seeded;

    internal void Seed(JsonArray rules, CancellationToken cancellationToken)
    {
        if (_seeded)
        {
            return;
        }

        for (int index = 0; index < rules.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rules[index] is JsonObject descriptor && descriptor["id"]?.GetValue<string>() is { } id)
            {
                _indexById.TryAdd(id, index);
            }
        }

        _seeded = true;
    }

    internal int Register(JsonArray rules, string id, string shortDescription)
    {
        ref int index = ref CollectionsMarshal.GetValueRefOrAddDefault(_indexById, id, out bool exists);
        if (!exists)
        {
            index = rules.Count;
            rules.Add(new JsonObject
            {
                ["id"] = id,
                ["shortDescription"] = new JsonObject { ["text"] = shortDescription }
            });
        }

        return index;
    }

    internal void RegisterImported(JsonArray rules, JsonObject descriptor)
    {
        if (descriptor["id"]?.GetValue<string>() is { } id && _indexById.TryAdd(id, rules.Count))
        {
            rules.Add(descriptor.DeepClone());
        }
    }

    internal void RebaseImportedIndex(JsonObject result)
    {
        if (result.ContainsKey("ruleIndex"))
        {
            result["ruleIndex"] = GetFirstAppendIndex(result["ruleId"]?.GetValue<string>());
        }
    }

    internal void SortAndRemap(JsonArray rules, JsonArray results, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JsonNode?[] descriptors = rules.ToArray();
        int[] sortedIndexByAppendIndex = new int[descriptors.Length];
        rules.Clear();

        // Keep pre-existing descriptors in stable order for equal IDs, including descriptors
        // that are not registration targets because they have no ID.
        foreach (var (descriptor, appendIndex) in descriptors
                     .Select((node, index) => (Descriptor: node, AppendIndex: index))
                     .Where(rule => rule.Descriptor is JsonObject)
                     .OrderBy(rule => rule.Descriptor!["id"]?.GetValue<string>(), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            sortedIndexByAppendIndex[appendIndex] = rules.Count;
            rules.Add(descriptor);
        }

        foreach (JsonObject result in results.OfType<JsonObject>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.ContainsKey("ruleIndex"))
            {
                continue;
            }

            string? id = result["ruleId"]?.GetValue<string>();
            if (id is null || result["ruleIndex"] is not JsonValue value || !value.TryGetValue(out int appendIndex)
                || (uint)appendIndex >= (uint)descriptors.Length || descriptors[appendIndex] is not JsonObject descriptor
                || !string.Equals(descriptor["id"]?.GetValue<string>(), id, StringComparison.Ordinal))
            {
                appendIndex = GetFirstAppendIndex(id);
            }

            result["ruleIndex"] = sortedIndexByAppendIndex[appendIndex];
        }
    }

    private int GetFirstAppendIndex(string? id)
    {
        return id is not null && _indexById.TryGetValue(id, out int index) ? index
            : throw new InvalidOperationException("The SARIF result has a rule index without a matching rule ID.");
    }
}
