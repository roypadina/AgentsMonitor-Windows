using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentsMonitor.Tests;

public sealed class NewKeyTests
{
    private const string MemoryKey = "AgentsMonitor.keyMemory";
    private static readonly NewKeyDefaults Hidden = new(Placement.Hidden, false);

    private static Seq<OpenRouterKeyUsage> Listing(params string[] ids) => ids.Select(id => new OpenRouterKeyUsage
    {
        Id = id, Name = id, Label = $"example...{id}", UsageDaily = 1, UsageWeekly = 1, UsageMonthly = 1
    }).ToSeq();

    private static Seq<OpenRouterKeyConfig> List(ref KeyMemory memory, Seq<OpenRouterKeyConfig> keys,
        NewKeyDefaults defaults, params string[] ids)
    {
        (memory, keys) = memory.SettleOpenRouter(AppStore.MergedConfigs(keys, Listing(ids)), keys, defaults);
        return keys;
    }

    [Fact]
    public void TheFirstListIsNotNewAndLaterKeysAre()
    {
        var memory = new KeyMemory();
        var keys = List(ref memory, [], Hidden, "a", "b");
        Assert.All(keys, key => Assert.Equal(Placement.More, key.Placement));
        Assert.Empty(memory.NewHidden);
        keys = List(ref memory, keys, Hidden, "a", "b", "c");
        Assert.Equal(new[] { Placement.More, Placement.More, Placement.Hidden }, keys.Select(key => key.Placement));
        Assert.Equal(new[] { true, true, false }, keys.Select(key => key.Counted));
        Assert.Equal(new[] { new KeyRef(KeyProvider.OpenRouter, "c") }, memory.NewHidden);
        var last = List(ref memory, keys, new(), "a", "b", "c", "d")[^1];
        Assert.Equal(Placement.More, last.Placement);
        Assert.True(last.Counted);
    }

    [Fact]
    public void AnEmptyFirstListCountsAsAList()
    {
        var memory = new KeyMemory();
        Assert.Empty(List(ref memory, [], Hidden));
        Assert.Equal(Placement.Hidden, List(ref memory, [], Hidden, "a")[0].Placement);
    }

    [Fact]
    public void AKeyThatWasAwayKeepsItsChoicesAlsoAfterARestart()
    {
        var memory = new KeyMemory();
        var keys = List(ref memory, [], Hidden, "a", "b");
        keys = [keys[0], keys[1] with { Placement = Placement.MenuBar, Counted = false, Nickname = "ci" }];
        keys = List(ref memory, keys, Hidden, "a");
        var saved = memory.Write();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"openRouterListed":true,"openRouterAway":[{"id":"b","source":"managed","placement":"menuBar","counted":false,"nickname":"ci"}],"newHidden":[]}
            """), saved));
        memory = KeyMemory.Read(Json.Parse(Json.Bytes(saved)))!;
        keys = List(ref memory, keys, Hidden, "a", "b");
        Assert.Equal(Placement.MenuBar, keys[1].Placement);
        Assert.False(keys[1].Counted);
        Assert.Equal("ci", keys[1].Nickname);
        Assert.Equal("b", keys[1].LastName);
        Assert.Equal("example...b", keys[1].LastLabel);
        Assert.Empty(memory.NewHidden);
        Assert.Empty(memory.OpenRouterAway);
    }

    [Fact]
    public void AnthropicKeys()
    {
        var memory = new KeyMemory();
        var pinned = new KeyPrefs { Placement = Placement.Popover };
        var prefs = ImmutableDictionary<string, KeyPrefs>.Empty.Add("b", pinned);
        (memory, prefs) = memory.SettleAnthropic(["a", "b"], prefs, Hidden);
        Assert.Equal(pinned, Assert.Single(prefs).Value);
        (memory, prefs) = memory.SettleAnthropic(["b"], prefs, Hidden);
        memory = KeyMemory.Read(Json.Parse(Json.Bytes(memory.Write())))!;
        (memory, prefs) = memory.SettleAnthropic(["a", "b", "c", "c"], prefs, Hidden);
        Assert.Equal(2, prefs.Count);
        Assert.Equal(pinned, prefs["b"]);
        Assert.Equal(new KeyPrefs { Placement = Placement.Hidden, Counted = false }, prefs["c"]);
        Assert.Equal(new[] { new KeyRef(KeyProvider.Anthropic, "c") }, memory.NewHidden);
        (_, prefs) = memory.SettleAnthropic(["d"], prefs, new(Placement.MenuBar));
        Assert.Equal(Placement.Popover, prefs["d"].Placement);
    }

    [Fact]
    public Task TheStoreSaysWhichKeysStartedHidden() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        store.Settings = store.Settings with { NewKeys = Hidden, OpenRouter = new OpenRouterSettings { ManagementKeyConfigured = true } };
        void Poll(Seq<OpenRouterKeyUsage>? listing) => store.ApplyOpenRouter(new OpenRouterFetch(
            listing, null, listing is null ? "Can't reach OpenRouter" : null,
            ImmutableDictionary<string, OpenRouterKeyUsage>.Empty, ImmutableDictionary<string, string>.Empty), SpendStore.Now);

        Poll(Listing("a"));
        Poll(null);
        Poll(Listing("a", "b", "c"));
        Assert.Equal(new[] { "b", "c" }, store.NewHiddenKeys().Select(key => key.Name));
        Assert.Empty(store.NewHiddenKeys(KeyProvider.Anthropic));
        Assert.Equal(1, store.MainSpendTotal.Keys);
        await store.Save();
        Assert.Equal(new[] { "or:b", "or:c" }, fixture.ReadState()[MemoryKey]!["newHidden"]!.AsArray().Select(Json.Str));
        await store.SetPlacement(Placement.Popover, "b");
        Assert.Equal("c", Assert.Single(store.NewHiddenKeys()).Name);
        await store.ShowNewKeys();
        Assert.Empty(store.NewHiddenKeys());
        Assert.Equal(Placement.More, store.OpenRouterKeys[^1].Placement);
        Assert.True(store.OpenRouterKeys[^1].Counted);
        Poll(Listing("a", "b", "c", "d"));
        await store.KeepNewKeysHidden();
        Assert.Empty(store.NewHiddenKeys());
        Assert.Equal(Placement.Hidden, store.OpenRouterKeys[^1].Placement);
        await store.DisconnectManagementKey();
        store.Settings = store.Settings with { OpenRouter = store.Settings.OpenRouter with { ManagementKeyConfigured = true } };
        Poll(Listing("d", "a", "b"));
        Assert.Equal(new[] { Placement.Hidden, Placement.More, Placement.Popover }, store.OpenRouterKeys.Select(key => key.Placement));
        Assert.Empty(store.NewHiddenKeys());
    });

    [Fact]
    public Task AManagedKeySavedByAnEarlierVersionCountsAsSeen() => SpendStore.Run(async fixture =>
    {
        await fixture.LoadKeys(new OpenRouterKeyConfig { Id = "a", Source = KeySource.Managed, Nickname = "ci" });
        var store = fixture.Store;
        store.Settings = store.Settings with { NewKeys = Hidden, OpenRouter = new OpenRouterSettings { ManagementKeyConfigured = true } };
        store.ApplyOpenRouter(new OpenRouterFetch(Listing("a", "b"), null, null,
            ImmutableDictionary<string, OpenRouterKeyUsage>.Empty, ImmutableDictionary<string, string>.Empty), SpendStore.Now);
        Assert.Equal("ci", store.OpenRouterKeys[0].Nickname);
        Assert.Equal("b", Assert.Single(store.NewHiddenKeys()).Name);
    });

    [Fact]
    public Task AnthropicRemembersKeysAfterAFailedCheckDisconnectAndRestart() => SpendStore.Run(async fixture =>
    {
        const string adminKey = "sk-ant-admin-made-up";
        var now = fixture.Clock.GetUtcNow();
        AnthropicSpendSnapshot Snapshot(params string[] ids) =>
            new(ids.Select(id => new AnthropicKeySpend(id, id, null, 1, 0, true,
                [new AnthropicDaySpend(new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero), 1, 0)], [])).ToSeq(),
                now, null, now, []);

        var store = fixture.Store;
        store.Settings = store.Settings with { NewKeys = Hidden };
        fixture.AnthropicSnapshot = Snapshot("a");
        await store.ConnectAnthropicAdminKey(adminKey);
        Assert.Empty(store.NewHiddenKeys());

        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        fixture.AnthropicSnapshot = null;
        await store.RefreshAnthropicSpendNow();
        Assert.IsType<AnthropicSpendState.Failed>(store.AnthropicSpend);

        fixture.AnthropicSnapshot = Snapshot("a", "b");
        await store.RefreshAnthropicSpendNow();
        Assert.Equal("b", Assert.Single(store.NewHiddenKeys(KeyProvider.Anthropic)).Name);
        Assert.Equal(1, store.MainSpendTotal.Keys);
        await store.SetPlacement(Placement.Hidden, [new KeyRef(KeyProvider.Anthropic, "b")]);
        Assert.Empty(store.NewHiddenKeys());
        await store.DisconnectAnthropicAdminKey();
        await store.Stop();

        var restarted = new SpendStore(fixture.Home) { AnthropicSnapshot = Snapshot("a", "b", "c") };
        try
        {
            await restarted.StartAndWaitForPoll();
            await restarted.Store.ConnectAnthropicAdminKey(adminKey);
            Assert.Equal("c", Assert.Single(restarted.Store.NewHiddenKeys(KeyProvider.Anthropic)).Name);
            Assert.Equal(new[] { true, false, false }, restarted.Store.KeyLines.Select(key => key.Counted));
            Assert.Equal(new[] { "a", "b", "c" }, restarted.ReadState()[MemoryKey]!["anthropicSeen"]!.AsArray().Select(Json.Str));
        }
        finally { await restarted.Store.Stop(); }
    });

    [Fact]
    public void TheFileTakesTheSettingAlongAndAnEarlierFileLeavesItAlone()
    {
        var settings = new Settings { NewKeys = Hidden };
        const string home = "/made-up";
        var text = AccountFile.Export([], settings, home).Text;
        var old = Regex.Replace(text, "    \"newKeys\": \\{[^}]+\\},\\n", "");
        Assert.NotEqual(text, old);
        old = Regex.Replace(old, "\"check\": \"[0-9a-f]{16}\"", "\"check\": \"\"");
        ulong check = 0xcbf29ce484222325;
        foreach (var c in old) check = unchecked((check ^ c) * 0x100000001b3);
        old = old.Replace("\"check\": \"\"", $"\"check\": \"{check:x16}\"", StringComparison.Ordinal);
        var plan = new AccountImportPlan(AccountFile.Read(Encoding.UTF8.GetBytes(old)), [], settings, home,
            new Dictionary<string, AccountFile.FolderFact>(), takeSettings: true);
        Assert.Equal(settings, plan.Materialize().Settings);
        var exported = AccountFile.Read(Encoding.UTF8.GetBytes(text));
        Assert.Equal("hidden", exported.Settings["newKeys.placement"]);
        Assert.Equal("false", exported.Settings["newKeys.counted"]);
        Assert.Equal(new NewKeyDefaults(), Settings.Read(new JsonObject())!.NewKeys);
    }
}
