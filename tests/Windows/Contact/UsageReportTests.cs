using System.Text.Json;
using AgentsMonitor.App;
using AgentsMonitor.Platform;
using PadinaKit;

namespace AgentsMonitor.Tests;

[Collection("Requests")]
public sealed class UsageReportTests
{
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
