using System.Text;
using System.Text.Json.Nodes;

namespace AgentsMonitor.Tests;

public sealed class CommandStateTests
{
    [Theory]
    [InlineData("waiting")]
    [InlineData("ok")]
    [InlineData("stale")]
    [InlineData("paused")]
    [InlineData("failed")]
    public void MatchesIgnoresAnUpdatedUsageCheck(string previousState)
    {
        var state = CommandState.Create("1", DateTimeOffset.UnixEpoch);
        state.Accounts.Add(new JsonObject { ["state"] = previousState, ["error"] = "Old reading error" });
        state.Keys.Add(new JsonObject { ["ref"] = "or:key-1", ["stale"] = true, ["error"] = "Old key error" });
        var after = state.Clone();
        after.Document["savedAt"] = 60;
        after.Document["lastAt"] = 60;
        after.Document["refreshing"] = true;
        after.Document["balance"] = 9;
        state.Document["sources"]!["openRouter"] = "waiting";
        after.Document["sources"]!["openRouter"] = "ok";
        after.Document["sources"]!["anthropic"] = "stale";
        after.Accounts[0]!["state"] = "ok";
        after.Accounts[0]!["numbers"] = new JsonObject { ["at"] = 60 };
        after.Accounts[0]!["retryAt"] = 120;
        after.Accounts[0]!.AsObject().Remove("error");
        after.Keys[0]!["stale"] = false;
        after.Keys[0]!.AsObject().Remove("error");
        after.Keys[0]!["today"] = 1;
        after.Keys[0]!["week"] = 2;
        after.Keys[0]!["month"] = 3;

        Assert.True(state.Matches(after));
        Assert.True(after.Matches(state));
        Assert.NotNull(after.Document["lastAt"]);
        Assert.NotNull(state.Accounts[0]!["error"]);
    }

    [Theory]
    [InlineData("signed-out")]
    [InlineData("refused")]
    [InlineData("needs-sign-in")]
    public void MatchesRejectsChangedSettingsOrLoginStatusEvenWithNewReadings(string loginState)
    {
        var state = CommandState.Create("1", DateTimeOffset.UnixEpoch);
        state.Settings["app.pollSeconds"] = 300;
        state.Accounts.Add(new JsonObject { ["state"] = "ok" });
        var after = state.Clone();
        after.Document["lastAt"] = 60;

        after.Settings["app.pollSeconds"] = 60;
        Assert.False(state.Matches(after));
        Assert.False(after.Matches(state));
        after.Settings["app.pollSeconds"] = 300;

        after.Accounts[0]!["state"] = loginState;
        Assert.False(state.Matches(after));
        Assert.False(after.Matches(state));
    }

    [Fact]
    public void ProtectionIsSavedButNotExported()
    {
        var settings = new Settings { CommandsMayChangeProtected = true };
        Assert.False(Settings.Read(new JsonObject())!.CommandsMayChangeProtected);
        Assert.True(Settings.Read(settings.Write())!.CommandsMayChangeProtected);
        using var dirs = new TestDirs();
        Assert.DoesNotContain("commandsMayChangeProtected", AccountFile.Export([], settings, dirs.Home().UserHome).Text);
    }

    [Fact]
    public Task SavePollAndStopWriteTheSnapshotOnTheStoreQueue() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = KitStore.Create(home, new TestClock(DateTimeOffset.UtcNow));
        var path = home.File("command-state.json");
        bool ending = false;
        store.CommandState = () => Encoding.UTF8.GetBytes(ending ? "final" : $"{store.Settings.PollSeconds}/{store.LastRefresh.HasValue}");
        try
        {
            await store.Start();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (File.ReadAllText(path) != "300/True") await Task.Delay(10, timeout.Token);
            store.Settings = store.Settings with { PollSeconds = 60 };
            await store.Save();
            Assert.Equal("60/True", File.ReadAllText(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally
        {
            ending = true;
            await store.Stop();
        }
        Assert.Equal("final", File.ReadAllText(path));
    });

    [Fact]
    public Task SavedStoreReloadsCommandChangesInItsMadeUpHome() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var store = KitStore.Create(home, clock);
        var host = store.Commands("1.0");
        store.CommandState = host.Snapshot;
        var account = new Account { Name = "Example", Kind = new AccountKind.Remote() };
        try
        {
            store.Settings = store.Settings with { CommandsMayChangeProtected = true };
            await store.SetAccounts([account], []);
            var answer = await host.Run(new(["settings", "set", "app.pollSeconds", "60", "keys.anthropicPeriod", "calendar"], null, home.UserHome));
            Assert.Equal(0, answer.Exit);
        }
        finally { await store.Stop(); }

        var reopened = KitStore.Create(home, clock, new Dictionary<Guid, UsageSnapshot?> { [account.Id] = null });
        try
        {
            await reopened.Start();
            Assert.Equal(account, Assert.Single(reopened.Accounts));
            Assert.True(reopened.Settings.CommandsMayChangeProtected);
            Assert.Equal(60, reopened.Settings.PollSeconds);
            Assert.Equal(AnthropicPeriod.Calendar, reopened.AnthropicPeriod);
            var files = Json.Parse(await File.ReadAllBytesAsync(home.File("state.json")));
            foreach (var key in new[] { "accounts", "settings", "openRouterKeys", "spendRules", "anthropicKeyPrefs", "spendGroups", "anthropicPeriod" })
                Assert.NotNull(Json.At(files, "AgentsMonitor." + key));
            Assert.Equal(60, Json.Int(CommandState.Decode(await File.ReadAllBytesAsync(home.File(CommandPlace.StateFileName)))!.Settings, "app.pollSeconds"));
        }
        finally { await reopened.Stop(); }
    });

    [Fact]
    public Task CommandImportSavesAnUndoAndChecksTheAddedAccount() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var now = DateTimeOffset.UtcNow;
        var clock = new TestClock(now.AddSeconds(-321));
        var store = KitStore.Create(home, clock);
        var host = store.Commands("1.0");
        store.CommandState = host.Snapshot;
        try
        {
            await store.Refresh(force: true);
            clock.Set(now);
            store.Settings = store.Settings with { CommandsMayChangeProtected = true };
            var portable = new Account { Name = "Portable", Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude-fixture")) };
            var file = AccountFile.Export([portable], new Settings { PollSeconds = 60, Thresholds = new AlertThresholds(86) }, home.UserHome);
            var answer = await host.Run(new(["settings", "import", "-", "--yes", "--json"], file.Text, home.UserHome));
            Assert.Equal(0, answer.Exit);
            Assert.Contains("Undo Import", answer.Out);
            Assert.Equal(portable.Name, Assert.Single(store.Accounts).Name);
            Assert.Equal(60, store.Settings.PollSeconds);
            Assert.Equal(86, store.Settings.Thresholds.Warning);
            Assert.True(store.Settings.CommandsMayChangeProtected);
            Assert.True(store.CanUndoAccountImport);
            Assert.True(File.Exists(home.AccountImportBackup));
            // The answer does not wait for the check of the added account.
            Assert.True(store.IsRefreshing);
            Assert.Equal(60, Json.Int(CommandState.Decode(await File.ReadAllBytesAsync(home.File(CommandPlace.StateFileName)))!.Settings, "app.pollSeconds"));

            for (var left = 1000; store.IsRefreshing && left > 0; left--) await Task.Delay(10);
            Assert.Equal(now, store.LastRefresh);

            var plan = await store.PlanAccountImport(AccountFile.Read(file.Bytes), takeSettings: true);
            store.Settings = store.Settings with { CommandsMayChangeProtected = false };
            var refusal = await Assert.ThrowsAsync<AccountFileException>(() => store.ApplyAccountImport(plan, Guid.NewGuid, checkUsage: false));
            Assert.Equal(AccountFileError.Stale, refusal.Error);
        }
        finally { await store.Stop(); }
    });
}
