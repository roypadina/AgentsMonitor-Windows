using System.Collections.Immutable;
using System.Text.Json;

namespace AgentsMonitor.Tests;

public sealed class UsageFactsTests
{
    // The relay's settings allowlist for agentsmonitor-windows, including settings owned by the kit.
    private const string Allowed = """
        claudeAccounts codexAccounts remoteAccounts pollSeconds alertsOn warningAlerts criticalAlerts extraUsageAlerts
        defaultThresholds toast sound macAlerts phoneAlerts phoneSelfHosted styleWarning styleCritical groupAlwaysExpanded
        menuBarMetric showPercent usageDot modelWindow menuBarSpend numberFollows numberSource numberVisible marks
        defaultLook providerBadge providerColors openRouterKeys openRouterManagement anthropicApi launchAtLogin
        installSource updateChecks autoInstall skippedVersion cardOrder barStyle barColor resetPlacement resetFormat
        resetPrefix captionColor chevron markStyle markColor markSource markBlocked markFollowed numberGlyph markProviderGap
        providerStripe providerLogo dimBlocked barLabels popoverGlyph expandOne detailEmail detailLimits detailResetDate
        detailPace detailSparklines detailExtraUsage popoverWidth cardGap cardPadding cardRadius nameWidth barThickness
        percentSize captionSize markSize markGap warnFrom blockedAt placeMenuBar placePopover placeMore placeHidden
        macAlertsOff phoneAlertsOn orBalance orDesktopAlerts orPhoneAlerts orKeysInMenu orKeysInPopover spendRules
        spendRulesOn anthropicCollapsed anthropicPins orKeysHidden orKeysUncounted anthropicKeysHidden
        anthropicKeysUncounted customTotals customTotalsPinned customTotalsMixed anthropicPeriod openRouterCollapsed
        totalsCollapsed geminiAccounts
        """;

    // The Mac's new-app snapshot, with Start with Windows off.
    private const string Defaults = """
        cardOrder=listed barStyle=outlined barColor=mono resetPlacement=underBar resetFormat=smart resetPrefix=none
        captionColor=tertiary chevron=onHover markStyle=bar markColor=steps markSource=higher markBlocked=solid markFollowed=none
        numberGlyph=false markProviderGap=false providerStripe=true providerLogo=true dimBlocked=false barLabels=true
        popoverGlyph=false expandOne=true detailEmail=true detailLimits=true detailResetDate=true detailPace=true
        detailSparklines=true detailExtraUsage=true popoverWidth=default cardGap=default cardPadding=default cardRadius=default
        nameWidth=default barThickness=default percentSize=default captionSize=default markSize=default markGap=default
        warnFrom=default blockedAt=default placeMenuBar=0 placePopover=0 placeMore=0 placeHidden=0 macAlertsOff=0
        phoneAlertsOn=0 orBalance=more orDesktopAlerts=true orPhoneAlerts=false orKeysInMenu=0 orKeysInPopover=0
        spendRules=0 spendRulesOn=0 anthropicPins=0 orKeysHidden=0 orKeysUncounted=0 anthropicKeysHidden=0 anthropicKeysUncounted=0
        customTotals=0 customTotalsPinned=0 customTotalsMixed=false anthropicPeriod=last30Days claudeAccounts=0 codexAccounts=0
        geminiAccounts=0 remoteAccounts=0 pollSeconds=300 alertsOn=true warningAlerts=true criticalAlerts=true extraUsageAlerts=true
        defaultThresholds=true toast=true sound=true macAlerts=false phoneAlerts=false phoneSelfHosted=false styleWarning=default
        styleCritical=default groupAlwaysExpanded=false numberFollows=room numberSource=higher numberVisible=always marks=all
        menuBarSpend=false defaultLook=true providerBadge=iconAndName providerColors=true openRouterKeys=0
        openRouterManagement=false anthropicApi=false launchAtLogin=false
        """;

    [Fact]
    public Task NewAppUsesMacDefaults() => Validate(new Settings());

    [Fact]
    public Task SettingsCoverTheConfiguredFeatures() => SpendStore.Run(async fixture =>
    {
        var settings = new Settings
        {
            PollSeconds = 30,
            MenuBarShowSpend = true,
            GroupAlwaysExpanded = true,
            NtfyServer = "https://push.example.invalid",
            NtfyDefaultTopic = "fixture-default-room",
            AlertStyles = new Dictionary<string, string> { ["warning"] = "meter", ["critical"] = "island" },
            Look = new() { NumberFollows = "local", PopoverGlyph = true, NumberGlyph = true, MarkProviderGap = true },
            OpenRouter = new() { ManagementKeyConfigured = true, NtfyEnabled = true, BalancePlacement = Placement.Popover },
        };
        var accounts = Enum.GetValues<Placement>().Select((placement, i) => new Account
        {
            Name = "fixture-account", LoginEmail = "unit@example.invalid", NtfyTopicOverride = "fixture-custom-room",
            NtfyEnabled = i != 3, DesktopAlerts = i != 1, Placement = placement, Kind = new AccountKind.Remote(),
            Provider = i == 1 ? Provider.Codex : i == 2 ? Provider.Gemini : Provider.Claude,
        }).ToSeq();
        var keys = Enum.GetValues<Placement>().Select((placement, i) => new OpenRouterKeyConfig
        {
            Id = $"fixture-key-{i}", Nickname = "fixture-key-name", Source = KeySource.Managed, Placement = placement, Counted = i != 3,
        }).ToSeq();
        var prefs = ImmutableDictionary<string, KeyPrefs>.Empty
            .Add("an-hidden", new() { Placement = Placement.Hidden, Counted = false })
            .Add("an-pinned", new() { Placement = Placement.Popover });
        Seq<SpendGroup> groups = [new() { Name = "fixture-total", Members = [new(KeyProvider.OpenRouter, keys[0].Id), new(KeyProvider.Anthropic, "an-hidden")] }];
        new StateFile(fixture.Home).Write(new(accounts, settings, keys, [new(), new() { Enabled = false }], prefs,
            groups, AnthropicPeriod.Calendar, [], StateFile.EmptyApp));
        await fixture.StartAndWaitForPoll();
        var now = fixture.Clock.GetUtcNow();
        fixture.AnthropicSnapshot = new([new("an-hidden", "fixture-an-name", null, 0, 0, true, [], [])], now, null, now, []);
        await fixture.Store.ConnectAnthropicAdminKey("sk-ant-admin-fixture");

        var report = UsageFacts.Settings(fixture.Store, true);
        AssertSettings(report, """
            pollSeconds=30 menuBarSpend=true groupAlwaysExpanded=true macAlerts=true phoneAlerts=true phoneSelfHosted=true
            phoneAlertsOn=3-5 macAlertsOff=1-2 styleWarning=meter styleCritical=island numberFollows=local popoverGlyph=true
            numberGlyph=true markProviderGap=true defaultLook=false orPhoneAlerts=true orBalance=popover openRouterManagement=true
            openRouterKeys=3-5 orKeysInMenu=1-2 orKeysInPopover=1-2 orKeysHidden=1-2 orKeysUncounted=1-2
            placeMenuBar=1-2 placePopover=1-2 placeMore=1-2 placeHidden=1-2 claudeAccounts=1-2 codexAccounts=1-2 geminiAccounts=1-2
            remoteAccounts=3-5 spendRules=1-2 spendRulesOn=1-2 anthropicApi=true anthropicPins=1-2 anthropicPeriod=calendar
            anthropicKeysHidden=1-2 anthropicKeysUncounted=1-2 customTotals=1-2 customTotalsPinned=1-2 customTotalsMixed=true launchAtLogin=true
            """);
        Assert.Equal(["Accounts: 2 Claude, 1 OpenAI, 1 Gemini", "Alerts: on"], UsageFacts.Diagnostics(fixture.Store));
        var json = JsonSerializer.Serialize(report);
        foreach (var text in new[] { "fixture-account", "unit@example.invalid", "fixture-custom-room", "fixture-default-room",
            "push.example.invalid", "fixture-key-", "fixture-an-name", "fixture-total" })
            Assert.DoesNotContain(text, json);
    });

    [Fact]
    public Task OddSettingsStillUseSafeValues()
    {
        var longText = new string('z', 2000);
        return Validate(new()
        {
            PollSeconds = int.MinValue,
            Thresholds = new(int.MaxValue, int.MinValue),
            NtfyDefaultTopic = longText,
            NtfyServer = longText,
            AlertStyles = new Dictionary<string, string> { ["warning"] = longText, ["critical"] = "Private" },
            Look = new() { NumberFollows = longText, PopoverWidth = int.MaxValue, MarkSize = int.MinValue },
        }, """
            pollSeconds=-2147483648 styleWarning=other styleCritical=other numberFollows=account
            popoverWidth=custom markSize=custom defaultLook=false defaultThresholds=false
            """);
    }

    private static Task Validate(Settings settings, string changes = "") => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var store = KitStore.Create(dirs.Home(), new TestClock(SpendStore.Now));
        store.Settings = settings;
        AssertSettings(UsageFacts.Settings(store, false), changes);
        await store.Stop();
    });

    private static void AssertSettings(IReadOnlyDictionary<string, string> report, string changes)
    {
        var allowed = WordsIn(Allowed).ToHashSet(StringComparer.Ordinal);
        Assert.All(report, pair =>
        {
            Assert.Contains(pair.Key, allowed);
            Assert.Matches(@"\A[A-Za-z0-9+.-]{1,16}\z", pair.Value);
        });
        var expected = new Dictionary<string, string>();
        foreach (var entry in WordsIn(Defaults).Concat(WordsIn(changes)))
        {
            var parts = entry.Split('=');
            expected[parts[0]] = parts[1];
        }
        Assert.Equal(expected.OrderBy(p => p.Key), report.OrderBy(p => p.Key));
    }

    private static string[] WordsIn(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
