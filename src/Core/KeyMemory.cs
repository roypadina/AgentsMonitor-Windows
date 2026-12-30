using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace AgentsMonitor;

/// <summary>A provider's first list is a baseline. Later keys are new once, even if they go away.</summary>
internal sealed record KeyMemory
{
    internal bool OpenRouterListed { get; init; }
    internal Seq<OpenRouterKeyConfig> OpenRouterAway { get; init; } = [];
    internal Seq<string>? AnthropicSeen { get; init; }
    internal Seq<KeyRef> NewHidden { get; init; } = [];

    internal KeyMemory Leave(Seq<OpenRouterKeyConfig> old, HashSet<string>? except = null)
    {
        var leaving = old.Where(key => key.Source == KeySource.Managed && except?.Contains(key.Id) != true)
            .ToDictionary(key => key.Id, StringComparer.Ordinal);
        if (leaving.Count == 0) return this;
        return this with
        {
            OpenRouterAway = OpenRouterAway.Where(key => !leaving.ContainsKey(key.Id))
                .Concat(leaving.Values.Select(key => key with { LastName = null, LastLabel = null })).ToSeq()
        };
    }

    internal (KeyMemory Memory, Seq<OpenRouterKeyConfig> Keys) SettleOpenRouter(
        Seq<OpenRouterKeyConfig> merged, Seq<OpenRouterKeyConfig> old, NewKeyDefaults defaults)
    {
        var memory = Leave(old, merged.Select(key => key.Id).ToHashSet(StringComparer.Ordinal));
        var known = old.Select(key => key.Id).ToHashSet(StringComparer.Ordinal);
        var away = memory.OpenRouterAway.ToDictionary(key => key.Id, StringComparer.Ordinal);
        var hidden = NewHidden.ToList();
        var keys = merged.Select(key =>
        {
            if (key.Source != KeySource.Managed || known.Contains(key.Id)) return key;
            if (away.Remove(key.Id, out var prior))
                return key with { Nickname = prior.Nickname, Placement = prior.Placement, Counted = prior.Counted };
            if (!OpenRouterListed) return key;
            if (defaults.Placement == Placement.Hidden) hidden.Add(new KeyRef(KeyProvider.OpenRouter, key.Id));
            return key with { Placement = defaults.Placement, Counted = defaults.Counted };
        }).ToSeq();
        return (memory with { OpenRouterListed = true, OpenRouterAway = away.Values.ToSeq(), NewHidden = hidden.ToSeq() }, keys);
    }

    internal (KeyMemory Memory, ImmutableDictionary<string, KeyPrefs> Prefs) SettleAnthropic(
        IEnumerable<string> ids, ImmutableDictionary<string, KeyPrefs> prefs, NewKeyDefaults defaults)
    {
        if (AnthropicSeen is null)
            return (this with { AnthropicSeen = ids.Concat(prefs.Keys).Distinct(StringComparer.Ordinal).ToSeq() }, prefs);

        var added = ids.Except(AnthropicSeen, StringComparer.Ordinal).ToArray();
        if (added.Length == 0) return (this, prefs);
        var hidden = NewHidden.ToList();
        var start = new KeyPrefs { Placement = defaults.Placement, Counted = defaults.Counted };
        foreach (var id in added)
        {
            if (prefs.ContainsKey(id)) continue;
            if (start != new KeyPrefs()) prefs = prefs.Add(id, start);
            if (start.Placement == Placement.Hidden) hidden.Add(new KeyRef(KeyProvider.Anthropic, id));
        }
        return (this with { AnthropicSeen = AnthropicSeen.Concat(added).ToSeq(), NewHidden = hidden.ToSeq() }, prefs);
    }

    internal JsonObject Write()
    {
        var result = new JsonObject
        {
            ["openRouterListed"] = OpenRouterListed,
            ["openRouterAway"] = new JsonArray(OpenRouterAway.Select(key => (JsonNode)key.Write()).ToArray()),
            ["newHidden"] = new JsonArray(NewHidden.Select(key => (JsonNode?)JsonValue.Create(key.ToString())).ToArray()),
        };
        if (AnthropicSeen is { } ids)
            result["anthropicSeen"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        return result;
    }

    internal static KeyMemory? Read(JsonNode? node)
    {
        if (node is not JsonObject) return null;
        var away = ReadList(Json.At(node, "openRouterAway"), OpenRouterKeyConfig.Read);
        var hidden = ReadList(Json.At(node, "newHidden"), Json.Str)?.Select(KeyRef.Parse).ToArray();
        return new KeyMemory
        {
            OpenRouterListed = StoredJson.Boolean(Json.At(node, "openRouterListed")) ?? true,
            OpenRouterAway = away?.Where(key => key.Source == KeySource.Managed).DistinctBy(key => key.Id, StringComparer.Ordinal)
                .Select(key => key with { LastName = null, LastLabel = null }).ToSeq() ?? [],
            AnthropicSeen = ReadList(Json.At(node, "anthropicSeen"), Json.Str)?.Distinct(StringComparer.Ordinal).ToSeq(),
            NewHidden = hidden is not null && hidden.All(key => key.HasValue)
                ? hidden.Select(key => key.GetValueOrDefault()).Distinct().ToSeq() : [],
        };
    }

    private static T[]? ReadList<T>(JsonNode? node, Func<JsonNode?, T?> read) where T : class
    {
        if (node is not JsonArray array) return null;
        var items = array.Select(read).OfType<T>().ToArray();
        return items.Length == array.Count ? items : null;
    }
}
