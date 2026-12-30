using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentsMonitor.Tests;

public sealed class CommandReviewTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);

    [Fact]
    public Task LiveRoomAndAccountsProjectFromTheStoresRecentSamples() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now.AddMinutes(-40));
        var account = Account("Work");
        var snapshots = new Dictionary<Guid, UsageSnapshot?> { [account.Id] = Session(30, Severity.Normal, clock.GetUtcNow()) };
        var store = KitStore.Create(home, clock, snapshots);
        try
        {
            await store.SetAccounts([account], []);
            await store.Refresh(force: true);
            clock.Set(Now);
            snapshots[account.Id] = Session(50, Severity.Normal, Now);
            await store.Refresh(force: true);
            var host = store.Commands("1");
            var room = await Ask(host, home, "room", "--json");
            var accountRow = await Ask(host, home, "accounts", "show", "Work", "--json");
            var roomRow = Assert.Single(Json.Arr(room, "usable")!);
            var limit = Assert.Single(Json.Arr(Json.At(accountRow, "numbers"), "limits")!);
            Assert.Equal("2027-01-15T09:40:00Z", Json.Str(roomRow, "fullAt"));
            Assert.Equal(Json.Str(roomRow, "fullAt"), Json.Str(limit, "fullAt"));
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task AlertsUseCurrentNumbersAndOnlyTrustClaudeSeverity() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now);
        var claude = Account("Claude fixture");
        var codex = new Account { Name = "Codex fixture", Provider = Provider.Codex, Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".codex")) };
        var stale = Account("Stale fixture");
        var snapshots = new Dictionary<Guid, UsageSnapshot?>
        {
            [claude.Id] = Session(15, Severity.Critical, Now),
            [codex.Id] = Session(85, Severity.Critical, Now),
            [stale.Id] = Session(99, Severity.Critical, Now)
        };
        var store = KitStore.Create(home, clock, snapshots);
        try
        {
            store.Settings = store.Settings with { Thresholds = new(90, 95) };
            await store.SetAccounts([claude, codex, stale], []);
            await store.Refresh(force: true);
            clock.Advance(AppStore.MinRefreshInterval);
            snapshots.Remove(stale.Id);  // the next check fails with old numbers on hand
            snapshots[codex.Id] = Session(92, Severity.Critical, Now);
            await store.Refresh(force: true);
            Assert.IsType<AccountState.Stale>(store.States[stale.Id]);
            var alerts = await Ask(store.Commands("1"), home, "alerts", "--json");
            Assert.Equal(new (string?, string?)[] { ("Claude fixture", "critical"), ("Codex fixture", "warning") },
                Json.Arr(alerts, "limits")!.Select(row => (Json.Str(row, "name"), Json.Str(row, "level"))));
        }
        finally { await store.Stop(); }
    });

    [Theory]
    [InlineData("set")]
    [InlineData("reset")]
    public async Task DuplicateSettingsAreUsageErrorsEvenWhenTheAppIsClosed(string action)
    {
        using var dirs = new TestDirs();
        var root = dirs.New();
        string[] args = action == "set" ? ["settings", "set", "app.pollSeconds", "60", "APP.POLLSECONDS", "180", "--json"]
            : ["settings", "reset", "app.pollSeconds", "APP.POLLSECONDS", "--json"];
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await new CommandProgram(new CommandEngine()).Run(args, Stream.Null, stdout, stderr, root, root, debugBuild: true);
        Assert.Equal(2, exit);
        Assert.Equal("Give each setting once.", Json.Str(Json.At(Json.Parse(stderr.ToString()), "error"), "message"));
    }

    [Fact]
    public Task SnapshotExcludesKeyIdsOutsidePrintableAscii() => SpendStore.Run(async fixture =>
    {
        string[] valid = ["good!~"];
        string[] invalid = ["bad\nline", "bad space", "bad\u007f", "bad-é"];
        await fixture.LoadKeys([.. valid.Concat(invalid).Select(id => new OpenRouterKeyConfig { Id = id, Source = KeySource.Managed })]);
        var store = fixture.Store;
        store.ApplyAnthropicSpend(new(
            new[] { "good-an", "bad\tan" }.Select(id => new AnthropicKeySpend(id, "Fixture", null, 0, 0, true, [], [])).ToSeq(),
            SpendStore.Now, null, SpendStore.Now, []));
        var host = store.Commands("1");
        string?[] expected = ["or:good!~", "an:good-an"];
        var state = CommandState.Decode(host.Snapshot())!;
        Assert.Equal(expected, state.Keys.Select(row => Json.Str(row, "ref")));
        var answer = await Ask(host, fixture.Home, "keys", "--json");
        Assert.Equal(expected, Json.Arr(answer, "keys")!.Select(row => Json.Str(row, "ref")));

        await Ask(host, fixture.Home, "keys", "rename", "or:good!~", "Renamed", "--json");
        Assert.Equal(valid.Concat(invalid), store.OpenRouterKeys.Select(key => key.Id));
    });

    [Fact]
    public Task SpendRuleSheetMergesItsEditsWithTheCommandsEdits() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        store.Settings = store.Settings with { CommandsMayChangeProtected = true };
        var opened = new SpendRule { Scope = new SpendScope.EachKey() };
        store.SpendRules = [opened];
        var id = Json.Id(opened.Id);
        var host = store.Commands("1");
        await Ask(host, fixture.Home, "rules", "edit", id, "--amount", "20", "--json");
        await Ask(host, fixture.Home, "rules", "disable", id, "--json");
        var draft = opened with { Level = AlertLevel.Critical };

        await store.SaveSpendRule(draft, opened);
        Assert.Equal(draft with { Threshold = 20, Enabled = false }, Assert.Single(store.SpendRules));
        await store.SaveSpendRule(draft with { Threshold = 30 }, opened);
        Assert.Equal(30, Assert.Single(store.SpendRules).Threshold);

        // The sheet changes only the unit and takes its kind, scope and amount back with it.
        opened = Assert.Single(store.SpendRules) with { Kind = SpendRuleKind.CapRemaining };
        store.SpendRules = [opened];
        await Ask(host, fixture.Home, "rules", "edit", id, "--kind", "spend", "--scope", "all", "--amount", "40", "--json");
        draft = opened with { Unit = SpendUnit.Percent };
        await store.SaveSpendRule(draft, opened);
        Assert.Equal(draft, Assert.Single(store.SpendRules));

        // The sheet's amount is in dollars, even though the command switched to percent.
        store.SpendRules = [opened];
        await Ask(host, fixture.Home, "rules", "edit", id, "--unit", "percent", "--json");
        draft = opened with { Threshold = 35 };
        await store.SaveSpendRule(draft, opened);
        Assert.Equal(draft, Assert.Single(store.SpendRules));

        // The sheet's scope cannot be combined with the command's cap value.
        opened = draft with { Kind = SpendRuleKind.Spend };
        store.SpendRules = [opened];
        await Ask(host, fixture.Home, "rules", "edit", id, "--kind", "cap-remaining", "--unit", "percent", "--amount", "50", "--json");
        draft = opened with { Scope = new SpendScope.AllKeys() };
        await store.SaveSpendRule(draft, opened);
        Assert.Equal(draft, Assert.Single(store.SpendRules));
    });

    [Theory]
    [InlineData("old", " old ")]
    [InlineData(null, " ")]
    public Task UnchangedKeyNameFieldKeepsTheCommandsRename(string? opened, string entered) => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        await fixture.LoadKeys(new OpenRouterKeyConfig { Id = "key-1", Source = KeySource.Managed, Nickname = opened });
        await Ask(store.Commands("1"), fixture.Home, "keys", "rename", "or:key-1", "Renamed", "--json");

        await store.SetNickname(entered, "key-1", editedFrom: opened);
        Assert.Equal("Renamed", Assert.Single(store.OpenRouterKeys).Nickname);
        await store.SetNickname(" Typed ", "key-1", editedFrom: opened);
        Assert.Equal("Typed", Assert.Single(store.OpenRouterKeys).Nickname);
    });

    [Fact]
    public Task CommandSucceedsWhenTheSnapshotWriteFailsAndTheNextPollRetriesIt() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = KitStore.Create(home, new TestClock(Now));
        var host = store.Commands("1");
        store.CommandState = host.Snapshot;
        string path = home.File(CommandPlace.StateFileName);
        Directory.CreateDirectory(path);
        try
        {
            var answer = await host.Run(new(["settings", "set", "app.pollSeconds", "60"], null, home.UserHome));
            Assert.Equal(0, answer.Exit);
            Assert.Equal(60, new StateFile(home).Load().Settings.PollSeconds);
            Assert.True(Directory.Exists(path));
            Directory.Delete(path);
            await store.Refresh(force: true);
            Assert.Equal(60, Json.Int(CommandState.Decode(await File.ReadAllBytesAsync(path))!.Settings, "app.pollSeconds"));
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task NewKeyCommandsReadAndPersistTheStoresDefaults() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = KitStore.Create(home, new TestClock(Now));
        var host = store.Commands("1");
        store.CommandState = host.Snapshot;
        try
        {
            store.Settings = store.Settings with { NewKeys = new(Placement.Hidden, false) };
            Assert.Equal("hidden", Json.Str(await Ask(host, home, "settings", "get", "keys.newShowIn", "--json"), "keys.newShowIn"));
            Assert.False(Json.Bool(await Ask(host, home, "settings", "get", "keys.newCounted", "--json"), "keys.newCounted"));
            await Ask(host, home, "settings", "set", "keys.newShowIn", "panel", "keys.newCounted", "on", "--json");
            Assert.Equal(new NewKeyDefaults(Placement.Popover, true), store.Settings.NewKeys);
            Assert.Equal(store.Settings.NewKeys, new StateFile(home).Load().Settings.NewKeys);
            var saved = CommandState.Decode(await File.ReadAllBytesAsync(home.File(CommandPlace.StateFileName)))!;
            Assert.Equal("panel", Json.Str(saved.Settings, "keys.newShowIn"));
            Assert.True(Json.Bool(saved.Settings, "keys.newCounted"));
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task NothingThatSendsOrInstallsStartsWithoutTheUsersLeave() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        var off = new SpendRule { Enabled = false };
        store.SpendRules = [off];
        store.Settings = store.Settings with
        {
            AlertsEnabled = false, WarningAlerts = false, CriticalAlerts = false, ExtraUsageAlerts = false,
            OpenRouter = store.Settings.OpenRouter with { NtfyEnabled = false }
        };
        var before = store.Settings;
        bool switched = false;
        var host = store.Commands("1", readSwitch: key => key == "app.updateInstall" ? false : null,
            writeSwitch: (_, _) => switched = true);
        string[][] commands =
        [
            ["settings", "set", "alerts.enabled", "on"], ["settings", "set", "alerts.warning", "on"],
            ["settings", "set", "alerts.critical", "on"], ["settings", "set", "alerts.extraUsage", "on"],
            ["settings", "set", "alerts.warningPercent", "1"], ["settings", "set", "alerts.criticalPercent", "91"],
            ["settings", "set", "keys.ntfyAlerts", "on"], ["settings", "set", "app.updateInstall", "on"],
            ["rules", "add", "--amount", "9"], ["rules", "enable", Json.Id(off.Id)]
        ];
        var missed = new List<string>();
        foreach (var args in commands)
        {
            var answer = await host.Run(new([.. args, "--json"], null, fixture.Home.UserHome));
            if (answer.Exit != 1 || Json.Str(Json.At(Json.Parse(answer.Err), "error"), "code") != "protected")
                missed.Add(string.Join(' ', args));
        }
        Assert.Empty(missed);
        Assert.Equal(before, store.Settings);
        Assert.Equal(off, Assert.Single(store.SpendRules));
        Assert.False(switched);
    });

    [Fact]
    public async Task NoAnswerTellsARightSecretFromAWrongOne()
    {
        const string secret = "topic-right";

        async Task<List<CommandAnswer>> Answers(string guess)
        {
            var result = new List<CommandAnswer>();
            await SpendStore.Run(async fixture =>
            {
                var store = fixture.Store;
                await fixture.LoadKeys(new OpenRouterKeyConfig { Id = "key-1", Source = KeySource.Managed, LastLabel = secret });
                await store.SetAccounts([Account("Work") with { Id = Guid.Parse("00000000-0000-4000-8000-000000000001") }], []);
                fixture.Secrets.Write(Ntfy.SecretName(Ntfy.Secret.Token), Encoding.UTF8.GetBytes(secret));
                fixture.Secrets.Write(Ntfy.SecretName(Ntfy.Secret.FallbackUrl), Encoding.UTF8.GetBytes(secret));
                store.Settings = store.Settings with { NtfyDefaultTopic = secret, CommandsMayChangeProtected = true };
                var host = store.Commands("1");
                string[][] commands =
                [
                    ["settings", "set", "alerts.ntfyTopic", guess], ["settings", "set", "alerts.ntfyToken", guess],
                    ["settings", "set", "alerts.ntfyFallback", guess], ["accounts", "show", guess],
                    ["keys", "rename", guess, "X"], ["accounts", "rename", "Work", guess], ["accounts", "list"],
                    ["keys", "rename", "or:key-1", guess], ["keys", "list"], ["totals", "add", guess], ["alerts"]
                ];
                foreach (var args in commands)
                {
                    var answer = await host.Run(new(args, null, fixture.Home.UserHome));
                    result.Add(answer with
                    {
                        Out = Regex.Replace(answer.Out.Replace(guess, "GUESS", StringComparison.Ordinal),
                            "totals\\.[0-9a-fA-F-]{36}", "item.ID"),
                        Err = answer.Err.Replace(guess, "GUESS", StringComparison.Ordinal)
                    });
                }
            });
            return result;
        }

        Assert.Equal(await Answers(secret), await Answers("topic-wrong"));
    }

    [Fact]
    public Task AnOpenTotalEditorKeepsCommandMembershipChanges() => SpendStore.Run(async fixture =>
    {
        KeyRef[] keys = [new(KeyProvider.OpenRouter, "a"), new(KeyProvider.OpenRouter, "b"),
            new(KeyProvider.OpenRouter, "c"), new(KeyProvider.OpenRouter, "d")];
        await fixture.LoadKeys([.. keys.Select(key => new OpenRouterKeyConfig { Id = key.Id, Source = KeySource.Managed })]);
        var store = fixture.Store;
        store.Settings = store.Settings with { CommandsMayChangeProtected = true };
        var id = await store.AddSpendGroup("Total", [keys[0], keys[1]]);
        var opened = Assert.Single(store.SpendGroups);
        await Ask(store.Commands("1"), fixture.Home, "totals", "edit", "Total", "--keys", "or:b,or:c", "--json");

        await store.SetSpendGroupMembers(id, [keys[0], keys[3], keys[3]], editedFrom: opened.Members);

        Assert.Equal(new[] { keys[3], keys[2] }, Assert.Single(store.SpendGroups).Members);
    });

    [Fact]
    public Task ACommandThatShowsANewKeyEndsItsNotice() => SpendStore.Run(async fixture =>
    {
        var a = new KeyRef(KeyProvider.OpenRouter, "a");
        var b = new KeyRef(KeyProvider.OpenRouter, "b");
        fixture.WriteState(new JsonObject
        {
            ["AgentsMonitor.openRouterKeys"] = CommandValue.Arr(new[] { a, b }, key =>
                new OpenRouterKeyConfig { Id = key.Id, Source = KeySource.Managed, Placement = Placement.Hidden }.Write()),
            ["AgentsMonitor.keyMemory"] = new KeyMemory { NewHidden = [a, b] }.Write()
        });
        await fixture.StartAndWaitForPoll();
        var store = fixture.Store;
        var host = store.Commands("1");

        await Ask(host, fixture.Home, "keys", "set", "or:a", "--show-in", "panel", "--json");

        Assert.Equal(b, Assert.Single(new StateFile(fixture.Home).Load().KeyMemory.NewHidden));
    });

    [Fact]
    public Task CommandSucceedsWithANoteWhenPreferencesCannotBeSavedAndTheNextPollRetries() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        var home = fixture.Home;
        var host = store.Commands("1");
        var path = home.File("state.json");
        Directory.CreateDirectory(path);
        var answer = await host.Run(new(["settings", "set", "app.pollSeconds", "60", "--json"], null, home.UserHome));
        Assert.True(answer.Exit == 0, answer.Err);
        Assert.Empty(answer.Err);
        Assert.Equal(60, store.Settings.PollSeconds);
        Assert.Equal("Not saved to disk yet. The app will try again.", Json.Str(Assert.Single(Json.Arr(Json.Parse(answer.Out), "notes")!)));

        var text = await host.Run(new(["settings", "set", "app.pollSeconds", "180"], null, home.UserHome));
        Assert.True(text.Exit == 0, text.Err);
        Assert.EndsWith("Not saved to disk yet. The app will try again.\n", text.Out);
        Directory.Delete(path);
        await store.Refresh(force: true);
        using var timeout = new CancellationTokenSource(SpendStore.Timeout);
        while (!File.Exists(path)) await Task.Delay(1, timeout.Token);
        Assert.Equal(180, new StateFile(home).Load().Settings.PollSeconds);
    });

    private static Account Account(string name) => new() { Name = name, Kind = new AccountKind.Remote() };

    private static UsageSnapshot Session(int percent, Severity severity, DateTimeOffset at) =>
        new([new LimitInfo("session", percent, severity, Now.AddHours(3))], null, at);

    private static async Task<System.Text.Json.Nodes.JsonNode?> Ask(AppStore.StoreCommandHost host, AppHome home, params string[] args)
    {
        var answer = await host.Run(new(args, null, home.UserHome));
        Assert.True(answer.Exit == 0, answer.Err);
        return Json.Parse(answer.Out);
    }
}
