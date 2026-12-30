using System.Collections.Immutable;

namespace AgentsMonitor;

public sealed partial class AppStore
{
    public ImmutableDictionary<string, KeyPrefs> AnthropicKeyPrefs { get; private set; } = ImmutableDictionary<string, KeyPrefs>.Empty;
    public Seq<SpendGroup> SpendGroups { get; private set; } = [];

    private KeyMemory keyMemory = new();

    private AnthropicPeriod anthropicPeriod = AnthropicPeriod.Last30Days;
    public AnthropicPeriod AnthropicPeriod
    {
        get => anthropicPeriod;
        set
        {
            if (anthropicPeriod == value) return;
            anthropicPeriod = value;
            NotifyChanged();
        }
    }

    public KeyPrefs AnthropicPrefs(string id) => AnthropicKeyPrefs.GetValueOrDefault(id) ?? new KeyPrefs();

    public Task SetPlacement(Placement placement, IReadOnlyList<KeyRef> refs)
    {
        EndNewKeyNotice(refs);
        UpdateKeyPrefs(refs, key => key with { Placement = placement }, prefs => prefs with { Placement = placement });
        return Save();
    }

    public Task SetCounted(bool counted, IReadOnlyList<KeyRef> refs)
    {
        UpdateKeyPrefs(refs, key => key with { Counted = counted }, prefs => prefs with { Counted = counted });
        return Save();
    }

    public Task SetCounted(bool counted, string keyId) => SetCounted(counted, [new KeyRef(KeyProvider.OpenRouter, keyId)]);
    public Task SetAnthropicPlacement(Placement placement, string keyId) => SetPlacement(placement, [new KeyRef(KeyProvider.Anthropic, keyId)]);
    public Task SetAnthropicCounted(bool counted, string keyId) => SetCounted(counted, [new KeyRef(KeyProvider.Anthropic, keyId)]);

    private void UpdateKeyPrefs(IReadOnlyList<KeyRef> refs, Func<OpenRouterKeyConfig, OpenRouterKeyConfig> changeKey,
        Func<KeyPrefs, KeyPrefs> changePrefs)
    {
        var selected = refs.ToHashSet();
        var keys = OpenRouterKeys.Select(key => selected.Contains(new KeyRef(KeyProvider.OpenRouter, key.Id)) ? changeKey(key) : key).ToSeq();
        UpdateOpenRouterKeys(keys);

        var prefs = AnthropicKeyPrefs;
        foreach (var reference in selected.Where(r => r.Provider == KeyProvider.Anthropic))
        {
            var value = changePrefs(AnthropicPrefs(reference.Id));
            prefs = value == new KeyPrefs() ? prefs.Remove(reference.Id) : prefs.SetItem(reference.Id, value);
        }
        if (prefs == AnthropicKeyPrefs) return;
        AnthropicKeyPrefs = prefs;
        NotifyChanged();
    }

    private void EndNewKeyNotice(IReadOnlyList<KeyRef> refs)
    {
        var remaining = keyMemory.NewHidden.Except(refs).ToSeq();
        if (remaining.Count == keyMemory.NewHidden.Count) return;
        keyMemory = keyMemory with { NewHidden = remaining };
        NotifyChanged();
    }

    public Seq<KeyLine> NewHiddenKeys(KeyProvider? provider = null)
    {
        if (keyMemory.NewHidden.Count == 0) return [];
        var pending = keyMemory.NewHidden.ToHashSet();
        return KeyLines.Where(line => line.Placement == Placement.Hidden && pending.Contains(line.Ref) &&
            (provider is null || line.Ref.Provider == provider)).ToSeq();
    }

    public Task ShowNewKeys()
    {
        var refs = NewHiddenKeys().Select(line => line.Ref).ToArray();
        EndNewKeyNotice(refs);
        UpdateKeyPrefs(refs, key => key with { Placement = Placement.More, Counted = true },
            _ => new KeyPrefs());
        return Save();
    }

    public Task KeepNewKeysHidden()
    {
        keyMemory = keyMemory with { NewHidden = [] };
        NotifyChanged();
        return Save();
    }

#if DEBUG
    /// <summary>As if these keys had just appeared, for the pictures.</summary>
    internal void SetNewKeysForTesting(Seq<KeyRef> refs)
    {
        var start = Settings.NewKeys;
        UpdateKeyPrefs(refs, key => key with { Placement = start.Placement, Counted = start.Counted },
            _ => new KeyPrefs { Placement = start.Placement, Counted = start.Counted });
        keyMemory = keyMemory with { NewHidden = refs };
        NotifyChanged();
    }
#endif

    public async Task<Guid> AddSpendGroup(string name = "New Total", IReadOnlyList<KeyRef>? members = null)
    {
        var group = new SpendGroup { Name = name, Members = (members ?? []).Distinct().ToSeq() };
        SpendGroups = SpendGroups.Append(group).ToSeq();
        NotifyChanged();
        await Save();
        return group.Id;
    }

    /// <summary>Undo of a removal: the same total, where it was.</summary>
    public Task RestoreSpendGroup(SpendGroup group, int at)
    {
        if (SpendGroups.Any(g => g.Id == group.Id)) return Task.CompletedTask;
        var groups = SpendGroups.ToList();
        groups.Insert(Math.Clamp(at, 0, groups.Count), group);
        SpendGroups = groups.ToSeq();
        NotifyChanged();
        return Save();
    }

    public Task RenameSpendGroup(Guid id, string name) => TrimmedOrNull(name) is { } trimmed
        ? UpdateSpendGroup(id, group => group with { Name = trimmed })
        : Task.CompletedTask;

    /// <summary>When saving an open editor, keep membership changes made since it opened.</summary>
    public Task SetSpendGroupMembers(Guid id, IReadOnlyList<KeyRef> members, IReadOnlyList<KeyRef>? editedFrom = null) =>
        UpdateSpendGroup(id, group =>
        {
            var merged = editedFrom is null ? members :
                members.Where(key => group.Members.Contains(key) || !editedFrom.Contains(key))
                    .Concat(group.Members.Where(key => !editedFrom.Contains(key)));
            return group with { Members = merged.Distinct().ToSeq() };
        });

    public Task SetShowsWhenCollapsed(bool on, Guid groupId) =>
        UpdateSpendGroup(groupId, group => group with { ShowsWhenCollapsed = on });

    public Task RemoveSpendGroup(Guid id)
    {
        var groups = SpendGroups.Where(g => g.Id != id).ToSeq();
        if (!SpendGroups.Equals(groups))
        {
            SpendGroups = groups;
            NotifyChanged();
        }
        return Save();
    }

    private Task UpdateSpendGroup(Guid id, Func<SpendGroup, SpendGroup> change)
    {
        if (SpendGroups.All(g => g.Id != id)) return Task.CompletedTask;
        var groups = SpendGroups.Select(g => g.Id == id ? change(g) : g).ToSeq();
        if (!SpendGroups.Equals(groups))
        {
            SpendGroups = groups;
            NotifyChanged();
        }
        return Save();
    }

    public Seq<KeyLine> KeyLines => SpendTotals.Lines(OpenRouterKeys, OpenRouterState, AnthropicSpend, AnthropicKeyPrefs);
    public SpendSources SpendSources => SpendTotals.Sources(OpenRouterState, OpenRouterConfigured, AnthropicSpend);
    public SpendTotal MainSpendTotal => SpendTotals.Main(KeyLines, SpendSources);

    public Seq<(SpendGroup Group, SpendTotal Total)> SpendGroupTotals
    {
        get
        {
            var lines = KeyLines;
            var sources = SpendSources;
            return SpendGroups.Select(g => (g, SpendTotals.Group(g, lines, sources))).ToSeq();
        }
    }
}
