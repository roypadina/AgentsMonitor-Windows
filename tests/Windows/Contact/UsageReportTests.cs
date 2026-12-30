using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentsMonitor.App;
using AgentsMonitor.Platform;
using PadinaKit;

namespace AgentsMonitor.Tests;

[Collection("Requests")]
public sealed class UsageReportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task UsageWaitsForWelcomeDismissalAndKeepsTheChoice(bool turnOff) => WpfHost.Run(async () =>
    {
        using var dirs = new TestDirs();
        using var relay = new TokenServer();
        relay.Answers.Enqueue((204, ""));
        var home = dirs.Home();
        var start = new DateTimeOffset(2026, 12, 20, 22, 30, 0, TimeSpan.Zero);
        var log = new Log(home);
        using var backend = new Backend(home, Endpoints.Test(home, relay.Address), new MemorySecrets(),
            new Questions(), new TestClock(start), log);
        var shell = new Shell(backend, log, preview: true);
        using var preview = shell.Kit;
        var app = preview.App with { FeedbackEndpoint = relay.Address, UpdateFeed = null };
        using var kit = new KitParts(shell, preview: false, fixtureApp: app);
        await kit.Begin(null, ranBefore: false, silent: true);
        var due = start.AddDays(1);
        var token = TestContext.Current.CancellationToken;
        Assert.False(await kit.Usage.SendIfDueAsync(due, start, token));

        var welcome = WelcomeWindow.Create(new Border(), kit.Usage, () => { }, () => { });
        welcome.ShowActivated = false;
        welcome.Show();
        try
        {
            Assert.False(await kit.Usage.SendIfDueAsync(due, start, token));
            Assert.Empty(relay.Requests);
            Assert.True(kit.Usage.AwaitingWelcome);
            var toggle = Assert.Single(Elements(welcome).OfType<CheckBox>(),
                box => AutomationProperties.GetName(box) == "Share anonymous usage data");
            Assert.True(toggle.IsChecked);
            if (turnOff)
            {
                toggle.IsChecked = false;
                Assert.False(kit.Usage.Enabled);
            }
            Assert.True(kit.Usage.AwaitingWelcome);
        }
        finally { welcome.Close(); }

        Assert.False(kit.Usage.AwaitingWelcome);
        var reopened = new UsageData(app, KitStore.For(app), 1, () => new(null, false, false));
        Assert.Equal(!turnOff, reopened.Enabled);
        Assert.Equal(!turnOff, await kit.Usage.SendIfDueAsync(due, start, token));
        Assert.Equal(turnOff ? 0 : 1, relay.Requests.Count);
    });

    private static IEnumerable<DependencyObject> Elements(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(Elements).Prepend(root);

    [Fact]
    public Task KitSendsWindowsReportWithoutAccountTextOrItsOwnSlugInOtherApps() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        using var relay = new TokenServer();
        relay.Answers.Enqueue((204, ""));
        var start = new DateTimeOffset(2026, 12, 20, 22, 30, 0, TimeSpan.Zero);
        var clock = new TestClock(start);
        var home = dirs.Home();
        using var backend = new Backend(home, Endpoints.Test(home, relay.Address), new MemorySecrets(),
            new Questions(), clock, new(home));
        var store = backend.Store;
        store.Settings = new()
        {
            NtfyServer = "https://push.example.invalid",
            NtfyDefaultTopic = "fixture-default-room",
            Look = new() { NumberFollows = "fixture-followed-account" },
        };
        await store.SetAccounts([new Account
        {
            Name = "fixture-account-name", LoginEmail = "unit@example.invalid", NtfyTopicOverride = "fixture-custom-room",
            NtfyEnabled = true, Kind = new AccountKind.Remote(),
        }], []);
        var app = new KitApp
        {
            Name = "Agents Monitor", Slug = KitParts.Slug, Repo = new(KitParts.Repository), Version = "1.25.1",
            DataFolder = home.Data, FeedbackEndpoint = relay.Address,
        };
        // The only candidate is this app, so the test needs no installed apps or registry fixtures.
        var data = new UsageData(app, new PadinaKit.KitStore(null), 1, () => new(null, false, false),
            new Dictionary<string, string> { [KitParts.Slug] = KitApps.UninstallKeys[KitParts.Slug] },
            newId: () => Guid.Parse("abcdef00-1234-4567-89ab-1234abcdef00"),
            appSettings: () => AgentsMonitor.UsageFacts.Settings(store, true));

        data.Start(start);
        data.Count("alerts", 2);
        data.Count("macAlerts", 2);
        data.Count("phoneAlerts");
        Assert.True(await data.SendIfDueAsync(start.AddDays(1), start, TestContext.Current.CancellationToken));
        var request = Assert.Single(relay.Requests);
        Assert.Equal(request, data.LastReport);
        using var payload = JsonDocument.Parse(request);
        var report = payload.RootElement;
        Assert.Equal(new[] { "app", "arch", "build", "counts", "day", "install", "installAge", "lang", "os", "otherApps", "settings", "version" },
            report.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal("agentsmonitor-windows", report.GetProperty("app").GetString());
        Assert.Equal("2026-12-21", report.GetProperty("day").GetString());
        Assert.Equal("ABCDEF00-1234-4567-89AB-1234ABCDEF00", report.GetProperty("install").GetString());
        Assert.Equal("1.25.1", report.GetProperty("version").GetString());
        Assert.Equal("1", report.GetProperty("build").GetString());
        Assert.Equal("1", report.GetProperty("installAge").GetString());
        Assert.Matches(@"\A(10|11)\z", report.GetProperty("os").GetString()!);
        Assert.Matches(@"\A(arm64|x86_64)\z", report.GetProperty("arch").GetString()!);
        Assert.Matches(@"\A([a-z]{2,3}|\?)\z", report.GetProperty("lang").GetString()!);
        Assert.Empty(report.GetProperty("otherApps").EnumerateArray());

        var settings = report.GetProperty("settings").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!);
        var expected = AgentsMonitor.UsageFacts.Settings(store, true).ToDictionary();
        expected.Add("installSource", "direct");
        expected.Add("updateChecks", "none");
        Assert.Equal(expected.OrderBy(p => p.Key), settings.OrderBy(p => p.Key));
        Assert.Equal("true", settings["phoneSelfHosted"]);
        Assert.Equal("account", settings["numberFollows"]);
        Assert.Equal(new Dictionary<string, int> { ["launches"] = 1, ["alerts"] = 2, ["macAlerts"] = 2, ["phoneAlerts"] = 1 },
            report.GetProperty("counts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()));
        foreach (var text in new[] { "fixture-account-name", "unit@example.invalid", "fixture-custom-room",
            "fixture-default-room", "push.example.invalid", "fixture-followed-account" })
            Assert.DoesNotContain(text, request);
        await backend.Stop();
    });
}
