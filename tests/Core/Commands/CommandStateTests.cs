using System.Text;
using System.Text.Json.Nodes;

namespace AgentsMonitor.Tests;

public sealed class CommandStateTests
{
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
    public Task CommandImportSavesAnUndoWithoutPollingOrChangingProtection() => OneThread.Run(async () =>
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
            Assert.Equal(now.AddSeconds(-321), store.LastRefresh);
            Assert.False(store.IsRefreshing);
            Assert.Equal(60, Json.Int(CommandState.Decode(await File.ReadAllBytesAsync(home.File(CommandPlace.StateFileName)))!.Settings, "app.pollSeconds"));

            var plan = await store.PlanAccountImport(AccountFile.Read(file.Bytes), takeSettings: true);
            store.Settings = store.Settings with { CommandsMayChangeProtected = false };
            var refusal = await Assert.ThrowsAsync<AccountFileException>(() => store.ApplyAccountImport(plan, Guid.NewGuid, checkUsage: false));
            Assert.Equal(AccountFileError.Stale, refusal.Error);
        }
        finally { await store.Stop(); }
    });
}
