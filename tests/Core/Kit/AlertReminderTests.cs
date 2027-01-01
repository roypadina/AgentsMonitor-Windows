namespace AgentsMonitor.Tests;

public sealed class AlertReminderTests
{
    [Fact]
    public Task AWarningKeepsItsLevelAndUsesTodaysNumbersWithoutAnnouncingAgain() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        var account = SampleAccount(fixture);
        var start = fixture.Clock.GetUtcNow();
        var reset = start.AddHours(1);
        var announcements = new List<Alert>();
        store.OnAlerts = (alerts, _) => announcements.AddRange(alerts);
        await store.SetAccounts([account], []);

        Task Poll(int percent, DateTimeOffset? resetsAt) => Refresh(fixture, account, [new("session", percent, resetsAt: resetsAt)]);

        await Poll(84, reset);
        var original = Assert.Single(announcements);
        var wake = start.AddMinutes(15);
        fixture.Clock.Set(wake);
        await Poll(97, reset.AddSeconds(15));
        Assert.Equal([AlertLevel.Warning, AlertLevel.Critical], announcements.Select(alert => alert.Level));

        var reminder = Assert.IsType<Alert>(store.CurrentAlert(original, start));
        Assert.Equal(original.Key, reminder.Key);
        Assert.Equal(AlertLevel.Warning, reminder.Level);
        Assert.Equal("97% used", reminder.Body);
        Assert.Equal(new AlertGauge(97, 80, reset.AddSeconds(15)), reminder.Gauge);
        await Poll(97, reset.AddSeconds(15));
        Assert.Equal(2, announcements.Count);

        var settings = store.Settings;
        store.Settings = settings with { ToastEnabled = false };
        Assert.Null(store.CurrentAlert(original, start));
        store.Settings = settings with { AlertsEnabled = false };
        Assert.Null(store.CurrentAlert(original, start));
        store.Settings = settings with { WarningAlerts = false };
        Assert.Null(store.CurrentAlert(original, start));
        store.Settings = settings with { Thresholds = new(98, 99) };
        Assert.Null(store.CurrentAlert(original, start));
        store.Settings = settings;

        Assert.Null(store.CurrentAlert(original, start, reset)); // The original window has ended, even within jitter.
        await Poll(74, reset.AddSeconds(15));
        Assert.Null(store.CurrentAlert(original, start));
        await Poll(97, reset.AddDays(1));
        Assert.Null(store.CurrentAlert(original, start));
        await store.SetAccounts([], []);
        Assert.Null(store.CurrentAlert(original, start));
    });

    [Fact]
    public Task ExtraUsageReminderNeedsTheOriginalActiveBurstAndUsesCurrentSpend() => SpendStore.Run(async fixture =>
    {
        var store = fixture.Store;
        var account = SampleAccount(fixture);
        var started = fixture.Clock.GetUtcNow();
        var snoozed = started.AddSeconds(5);
        var bursts = new List<Alert>();
        store.OnAlerts = (alerts, _) => bursts.AddRange(alerts.Where(alert => alert.Key == "spendBurst"));
        await store.SetAccounts([account], []);

        async Task Poll(long amount, DateTimeOffset date, bool enabled = true)
        {
            fixture.Clock.Set(date);
            var percent = (int)(amount * 100 / 80_000);
            await Refresh(fixture, account, [], new SpendInfo(amount, 80_000, 2, "USD", percent, Severity.Normal, enabled));
        }

        await Poll(5_000, started.AddMinutes(-1));
        await Poll(5_250, started);
        var original = Assert.Single(bursts);
        var wake = snoozed.AddMinutes(15);
        await Poll(6_000, wake);
        Assert.Single(bursts);
        var reminder = Assert.IsType<Alert>(store.CurrentAlert(original, snoozed));
        Assert.Equal("$60.00", reminder.Gauge?.Value);
        Assert.Equal("$60.00 of $800.00 this month", reminder.Body);
        Assert.Null(store.CurrentAlert(original, snoozed, wake + AlertEngine.SpendBurstIdle));

        var nextBurst = wake + AlertEngine.SpendBurstIdle + TimeSpan.FromSeconds(1);
        await Poll(7_000, nextBurst);
        Assert.Equal(2, bursts.Count);
        Assert.Null(store.CurrentAlert(original, snoozed));
        await Poll(7_000, nextBurst, enabled: false);
        Assert.Null(store.CurrentAlert(bursts[1], nextBurst));
        await Poll(7_000, nextBurst, enabled: true);
        Assert.Null(store.CurrentAlert(bursts[1], nextBurst));
    });

    [Fact]
    public Task SpendRuleRemindersUseTheirOwnResetWindows() => SpendStore.Run(async fixture =>
    {
        await fixture.LoadKeys(new OpenRouterKeyConfig { Id = "sample", Source = KeySource.Managed });
        var store = fixture.Store;
        store.Settings = store.Settings with { OpenRouter = store.Settings.OpenRouter with { ManagementKeyConfigured = true } };
        var balance = new SpendRule { Kind = SpendRuleKind.Balance, Threshold = 10 };
        var cap = new SpendRule { Kind = SpendRuleKind.CapRemaining, Scope = new SpendScope.EachKey(), Window = SpendWindow.UtcMonth, Threshold = 10 };
        var spend = new SpendRule { Kind = SpendRuleKind.Spend, Window = SpendWindow.UtcDay, Threshold = 3 };
        store.SpendRules = [balance, cap, spend];
        var sunday = new DateTimeOffset(2026, 11, 8, 23, 55, 0, TimeSpan.Zero);
        var monday = sunday.AddMinutes(15);
        var tuesday = monday.AddDays(1);
        var snapshot = new OpenRouterSnapshot(
            [new() { Id = "sample", Label = "Sample", Limit = 20, LimitRemaining = 5, LimitReset = "weekly", UsageDaily = 4 }],
            new(15, 10), null, sunday);
        var engine = new AlertEngine();
        var alerts = engine.EvaluateSpendRules(store.SpendRules, snapshot, _ => "Sample", (_, _) => null, sunday);
        Alert Original(SpendRule rule) => Assert.Single(alerts, alert => alert.Key.Split('|')[1] == Json.Id(rule.Id));

        store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(snapshot with { Balance = new(15, 11) }));
        Assert.Equal("$4.00 left · below $10.00", store.CurrentAlert(Original(balance), sunday, monday)?.Body);
        Assert.Null(store.CurrentAlert(Original(cap), sunday, monday));
        Assert.NotNull(store.CurrentAlert(Original(cap), monday, tuesday));
        Assert.Null(store.CurrentAlert(Original(spend), sunday, monday));

        store.SpendRules = [balance with { Enabled = false }, cap with { Level = AlertLevel.Critical }, spend];
        Assert.Null(store.CurrentAlert(Original(balance), sunday, monday));
        Assert.Null(store.CurrentAlert(Original(cap), monday, tuesday));
        store.SetOpenRouterStateForTesting(new OpenRouterState.Stale(snapshot, "Sample service unavailable"));
        Assert.Null(store.CurrentAlert(Original(spend), monday, monday));
    });

    [Fact]
    public Task RemovedKeysAndManagementBalanceAreExcludedBeforeTheNextPoll() => SpendStore.Run(async fixture =>
    {
        var removed = OpenRouter.PastedId(Guid.NewGuid());
        var kept = OpenRouter.PastedId(Guid.NewGuid());
        await fixture.LoadKeys(new() { Id = removed, Source = KeySource.Pasted }, new() { Id = kept, Source = KeySource.Pasted });
        var store = fixture.Store;
        store.Settings = store.Settings with { OpenRouter = store.Settings.OpenRouter with { ManagementKeyConfigured = true } };
        var single = new SpendRule { Scope = new SpendScope.Key(removed), Threshold = 7 };
        var total = new SpendRule { Threshold = 7 };
        var balance = new SpendRule { Kind = SpendRuleKind.Balance, Threshold = 10 };
        store.SpendRules = [single, total, balance];
        var now = fixture.Clock.GetUtcNow();
        var snapshot = new OpenRouterSnapshot(
            [new() { Id = removed, UsageDaily = 8 }, new() { Id = kept, UsageDaily = 4 }], new(15, 10), null, now);
        store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(snapshot));
        var alerts = new AlertEngine().EvaluateSpendRules(store.SpendRules, snapshot, _ => "Sample", (_, _) => null, now);
        Alert Original(SpendRule rule) => Assert.Single(alerts, alert => alert.SpendRule?.Id == rule.Id);
        Assert.All(alerts, alert => Assert.NotNull(store.CurrentAlert(alert, now)));

        await store.RemoveKey(removed);
        Assert.Contains(Assert.IsType<OpenRouterState.Ok>(store.OpenRouterState).Snapshot.Keys, key => key.Id == removed);
        Assert.Null(store.CurrentAlert(Original(single), now));
        Assert.Null(store.CurrentAlert(Original(total), now));

        store.SpendRules = [single, total with { Threshold = 3 }, balance];
        Assert.Equal("$4.00 spent today (UTC) · over $3.00", store.CurrentAlert(Original(total), now)?.Body);
        Assert.NotNull(store.CurrentAlert(Original(balance), now));
        await store.DisconnectManagementKey();
        Assert.NotNull(Assert.IsType<OpenRouterState.Ok>(store.OpenRouterState).Snapshot.Balance);
        Assert.Null(store.CurrentAlert(Original(balance), now));
    });

    [Fact]
    public Task ASpendRuleReminderKeepsItsKindKeyAndWindowButUsesTheNewThreshold() => SpendStore.Run(async fixture =>
    {
        await fixture.LoadKeys(new() { Id = "first", Source = KeySource.Managed }, new() { Id = "other", Source = KeySource.Managed });
        var store = fixture.Store;
        var rule = new SpendRule { Scope = new SpendScope.Key("first"), Window = SpendWindow.UtcDay, Threshold = 3 };
        var now = fixture.Clock.GetUtcNow();
        var snapshot = new OpenRouterSnapshot(
            [new() { Id = "first", UsageDaily = 5, UsageWeekly = 9, Limit = 10, LimitRemaining = 1 }, new() { Id = "other", UsageDaily = 6 }],
            null, null, now);
        store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(snapshot));
        var alert = Assert.Single(new AlertEngine().EvaluateSpendRules([rule], snapshot, _ => "Sample", (_, _) => null, now));

        store.SpendRules = [rule with { Threshold = 4 }];
        Assert.Equal("$5.00 spent today (UTC) · over $4.00", store.CurrentAlert(alert, now)?.Body);

        foreach (var changed in new[]
        {
            rule with { Kind = SpendRuleKind.CapRemaining },
            rule with { Scope = new SpendScope.Key("other") },
            rule with { Scope = new SpendScope.EachKey() },
            rule with { Window = SpendWindow.UtcWeek },
        })
        {
            store.SpendRules = [changed];
            Assert.NotEmpty(new AlertEngine().EvaluateSpendRules([changed], snapshot, _ => "Sample", (_, _) => null, now));
            Assert.Null(store.CurrentAlert(alert, now));
        }
    });

    private static Account SampleAccount(SpendStore fixture) =>
        new() { Name = "Sample", Kind = new AccountKind.Local(Path.Combine(fixture.Home.UserHome, ".sample")) };

    private static async Task Refresh(SpendStore fixture, Account account, LimitInfo[] limits, SpendInfo? spend = null)
    {
        fixture.ClaudeUsage = new Dictionary<string, UsageSnapshot> { [account.Name] = new(limits, spend, fixture.Clock.GetUtcNow()) };
        await fixture.Store.Refresh(force: true).WaitAsync(SpendStore.Timeout);
        Assert.IsType<AccountState.Ok>(fixture.Store.States[account.Id]);
    }
}
