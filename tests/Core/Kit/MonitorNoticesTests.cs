using System.Text.Json.Nodes;
using AgentsMonitor.App;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class MonitorNoticesTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly NoticePrivacy Plain = new([], []);

    [Theory]
    [InlineData(true, 202, 0, "phoneSent")]
    [InlineData(false, 429, 204, "phoneSent")]
    [InlineData(false, 429, 503, "phoneFailed")]
    [InlineData(false, -1, 204, "phoneSent")]
    public Task ChannelsShareIdAndOnlyRecordActualResults(bool popup, int primary, int fallback, string phone) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var file = Path.Combine(dirs.New(), MonitorNotices.FileName);
        var clock = new TestClock(Now);
        var window = SynchronizationContext.Current!;
        var notices = new MonitorNotices(file, clock, action => window.Post(_ => action(), null));
        notices.Start(7);
        var settings = new Settings { ToastEnabled = popup, NtfyDefaultTopic = "TOPIC_MARKER" };
        var account = new Account
        {
            Name = "Studio", LoginEmail = "EMAIL_MARKER@example.invalid", DesktopAlerts = true, NtfyEnabled = true,
            Kind = new AccountKind.Remote(), NtfyTopicOverride = "TOPIC_OVERRIDE_MARKER",
        };
        var alert = new Alert(account.Id, account.Name, "LIMIT_ID_MARKER", "Studio — Session", "82% used", AlertLevel.Warning);
        var secrets = new MemorySecrets();
        Ntfy.SetSecret(secrets, Ntfy.Secret.Token, "TOKEN_MARKER");
        Ntfy.SetSecret(secrets, Ntfy.Secret.FallbackUrl, "https://ntfy.sh/FALLBACK_MARKER");
        var logs = new List<string>();
        var handler = new ClientHandler(n => n == 0 && primary < 0
            ? throw new HttpRequestException("ERROR_MARKER") : ClientHandler.Reply(n == 0 ? primary : fallback));
        using var sender = new NtfySender(secrets, clock, handler, logs.Add);
        var channels = new Channels(popup, accepted: true, clock);
        var delivery = new AlertDelivery(() => settings, channels, sender);
        Assert.Equal(1, delivery.Deliver([alert], account, out var desktop, out var pushes, a => notices.Watch(a, Plain)));
        Assert.Equal((1, 1), (desktop, pushes));
        await sender.Finish();
        await Task.Yield();  // Let the sender's already-posted completion run before quit.
        Assert.Equal(fallback == 0 ? 1 : 2, handler.Requests.Length);
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var entry = Assert.Single(notices.History.LoadNow().Entries);
        Assert.Equal(entry.Id, channels.WindowsId);
        Assert.Equal(!popup, channels.Banner);
        if (popup) Assert.Equal(entry.Id, channels.PopupId);
        Assert.Equal(phone, Assert.Single(entry.Steps, s => s.What.StartsWith("phone", StringComparison.Ordinal)).What);
        var shown = Assert.Single(entry.Steps, s => s.What == NoticeWhat.Shown);
        Assert.Equal(popup ? null : "banner", shown.Code);
        if (!popup) Assert.Equal("Shown as a Windows notification", MonitorNotices.Words(shown));
        Assert.Equal(NoticeOutcomeKind.Quiet, entry.Outcome(showing: false).Kind);
        Assert.Equal("Studio — Session", entry.Title);
        Assert.Equal("82% used", entry.Place);
        Assert.Empty(entry.Refs);
        Assert.Null(entry.Text);

        var fileAndLog = File.ReadAllText(file) + string.Join("\n", logs);
        foreach (var marker in new[] { "EMAIL_MARKER", "LIMIT_ID_MARKER", "TOPIC_MARKER", "TOPIC_OVERRIDE_MARKER", "FALLBACK_MARKER", "TOKEN_MARKER", "ERROR_MARKER" })
            Assert.DoesNotContain(marker, fileAndLog, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData((int)PopupEnd.User, "closed", "you", null)]
    [InlineData((int)PopupEnd.Timer, "timedOut", "app", null)]
    [InlineData((int)PopupEnd.Quit, "interrupted", "app", "quit")]
    [InlineData((int)PopupEnd.Locked, "timedOut", "app", "locked")]
    [InlineData((int)PopupEnd.FullScreen, "timedOut", "app", "fullScreen")]
    [InlineData((int)PopupEnd.Quiet, "timedOut", "app", "windowsQuiet")]
    [InlineData((int)PopupEnd.NoDisplay, "timedOut", "app", "noScreen")]
    [InlineData((int)PopupEnd.NoPlacement, "timedOut", "app", "noPlacement")]
    [InlineData((int)PopupEnd.Error, "timedOut", "app", "popupError")]
    public async Task GroupEndsEachAnnouncedEntryForTheActualReason(int reason, string what, string who, string? code)
    {
        var end = (PopupEnd)reason;
        var clock = new TestClock(Now);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var queue = new PopupQueue(clock);
        var entries = Enumerable.Range(0, 6).Select(_ => Entry(queue, notices, Sample())).ToArray();
        queue.Flush();
        foreach (var item in entries) item.Complete(shown: true);
        queue.Preview(new(Sample(), PopupStyle.Capsule));
        queue.Dismiss(queue.Previewed!);
        foreach (var item in entries) item.Complete(shown: true); // Redrawing after the preview adds no step.
        queue.DismissBlock(end);
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var loaded = notices.History.LoadNow().Entries;
        Assert.Equal(entries.Length, loaded.Count);
        foreach (var item in loaded)
        {
            Assert.Contains(entries, row => row.Id == item.Id);
            Assert.Collection(item.Steps, step => Assert.Equal(NoticeWhat.Shown, step.What),
                step => Assert.Equal((what, who, code), (step.What, step.Who, step.Code)));
            Assert.Equal(what == NoticeWhat.TimedOut ? NoticeOutcomeKind.Missed : NoticeOutcomeKind.Quiet, item.Outcome(false).Kind);
        }
    }

    [Fact]
    public async Task AHiddenReminderRetriesAndReturnsBesideANewerAlert()
    {
        var clock = new TestClock(Now);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var queue = new PopupQueue(clock);
        var warning = Entry(queue, notices, Sample());
        queue.Flush();
        warning.Complete(shown: true);
        Assert.True(queue.Snooze(warning));
        warning.BeginReminder(Now);
        warning.Notice!.Snooze(Now, TimeSpan.FromMinutes(15));
        var critical = Entry(queue, notices, Sample() with { Level = AlertLevel.Critical, Body = "96% used" });
        queue.Flush();
        critical.Complete(shown: true);

        var retried = false;
        warning.AwaitPresentation(() => retried = true);
        queue.Enqueue(warning);
        queue.Flush();
        queue.Dismiss(warning);  // The returned row is behind "+N more".
        Assert.True(retried);
        Assert.True(await notices.Flush(Wait));
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Snoozed], Steps(notices, warning.Id));

        clock.Advance(TimeSpan.FromMinutes(16));
        warning.AwaitPresentation(() => Assert.Fail("The visible row should not retry"));
        queue.Enqueue(warning);
        queue.Flush();
        Assert.True(warning.RefreshReminder((alert, _) => alert with { Body = "87% used" }, _ => PopupStyle.Capsule));
        warning.Complete(shown: true);
        queue.Dismiss(critical, PopupEnd.User);
        Assert.True(queue.Snooze(warning));
        warning.BeginReminder(clock.GetUtcNow());
        warning.Notice.Snooze(clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        Assert.False(warning.RefreshReminder((_, _) => null, _ => PopupStyle.Capsule));
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Snoozed, NoticeWhat.ShownAgain, NoticeWhat.Snoozed, NoticeWhat.Resolved],
            Steps(notices, warning.Id));
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Closed], Steps(notices, critical.Id));
        var returned = notices.History.LoadNow().Entries.Single(e => e.Id == warning.Id);
        Assert.Equal("over", returned.Steps[^1].Code);
        Assert.Equal("87% used", warning.Alert.Body);
        Assert.Equal("82% used", returned.Place);
    }

    [Fact]
    public async Task BannerFallbackAndPhoneFailureDoNotBecomeMissed()
    {
        var clock = new TestClock(Now);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var queue = new PopupQueue(clock);
        var alert = Sample();
        var banner = notices.Watch(alert, Plain);
        var refused = notices.Watch(alert, Plain);
        queue.Enqueue(new(alert, PopupStyle.Capsule, completed: _ => banner.Windows(true), notice: banner));
        queue.Enqueue(new(alert, PopupStyle.Capsule, completed: _ => refused.Windows(false), notice: refused));
        queue.Clear(PopupEnd.Locked);
        refused.Phone(false);
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var entries = notices.History.LoadNow().Entries;
        var shown = entries.Single(entry => entry.Id == banner.Id);
        Assert.Equal((NoticeWhat.Shown, "banner"), (Assert.Single(shown.Steps).What, shown.Steps[0].Code));
        var failed = entries.Single(entry => entry.Id == refused.Id);
        Assert.Equal([NoticeWhat.NotShown, NoticeWhat.PhoneFailed], failed.Steps.Select(s => s.What).ToArray());
        Assert.Equal("locked", failed.Steps[0].Code);
        Assert.All(entries, e => Assert.Equal(NoticeOutcomeKind.Quiet, e.Outcome(false).Kind));
    }

    [Fact]
    public async Task RestartEndsOnlyOpenEntriesOnceAndTrimsApartFromUsage()
    {
        using var dirs = new TestDirs();
        var dir = dirs.New();
        var path = Path.Combine(dir, MonitorNotices.FileName);
        var usage = Path.Combine(dir, "history.jsonl");
        File.WriteAllText(usage, "USAGE_MARKER");
        var clock = new TestClock(Now);
        var seed = new NoticeHistory(path, clock);
        var open = Add("open", new(Now, NoticeWhat.Shown, NoticeWho.App), new(Now, NoticeWhat.Acted, NoticeWho.You, "copied"),
            new(Now, NoticeWhat.PhoneFailed, NoticeWho.App));
        var snoozed = Add("snoozed", new(Now, NoticeWhat.Shown, NoticeWho.App),
            new(Now, NoticeWhat.Snoozed, NoticeWho.You, Until: Now.AddHours(1)));
        var banner = Add("banner", new NoticeStep(Now, NoticeWhat.Shown, NoticeWho.App, "banner"));
        var closed = Add("closed", new(Now, NoticeWhat.Shown, NoticeWho.App), new(Now, NoticeWhat.Closed, NoticeWho.You));
        var old = Add("old", new NoticeStep(Now.AddDays(-8), NoticeWhat.Shown, NoticeWho.App));
        for (var i = 0; i < 2; i++)
        {
            var restarted = new MonitorNotices(path, clock);
            restarted.Start(7);
            Assert.True(await restarted.Flush(Wait, PopupEnd.Quit));
            var entries = restarted.History.LoadNow().Entries;
            Assert.DoesNotContain(entries, e => e.Id == old);
            foreach (var id in new[] { open, snoozed, banner, closed })
            {
                var entry = entries.Single(e => e.Id == id);
                Assert.Equal(id == open || id == snoozed ? 1 : 0, entry.Steps.Count(step => step.Code == "quit"));
                Assert.Equal(id == open ? NoticeOutcomeKind.Handled : NoticeOutcomeKind.Quiet, entry.Outcome(false).Kind);
            }
        }
        Assert.Equal("USAGE_MARKER", File.ReadAllText(usage));

        Guid Add(string title, params NoticeStep[] steps)
        {
            var entry = new NoticeEntry { Kind = "limit", Title = title, Steps = steps };
            seed.BeginNow(entry);
            return entry.Id;
        }
    }

    [Fact]
    public Task HistoryDoesNotWriteMaskedLabelsOrUsageSettings() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now);
        var path = home.File(MonitorNotices.FileName);
        var notices = new MonitorNotices(path, clock);
        notices.Start(7);
        var key = new OpenRouterKeyConfig { Id = "HASH_MARKER", LastLabel = "MASKED_MARKER", Source = KeySource.Managed };
        var privacy = new NoticePrivacy([key], [key.LastLabel, "TOPIC_MARKER"]);
        var cap = new Alert(OpenRouter.AlertAccountId, "ACCOUNT_METADATA_MARKER", "or|RULE_MARKER|" + key.Id,
            "OpenRouter — " + key.DisplayName + " cap", "$8.70 left · below $10.00", AlertLevel.Warning);
        var balance = cap with { Key = "or|BALANCE_RULE_MARKER|balance", Title = "OpenRouter — balance" };
        notices.Watch(cap, privacy).Windows(true);
        notices.Watch(balance, privacy).Windows(true);

        var store = KitStore.Create(home, clock);
        var before = UsageFacts.Settings(store, startsWithWindows: false);
        store.App = System.Text.Json.JsonSerializer.SerializeToElement(new JsonObject { [MonitorNotices.DaysKey] = 3 });
        Assert.Equal(before.OrderBy(p => p.Key), UsageFacts.Settings(store, startsWithWindows: false).OrderBy(p => p.Key));
        await store.Stop();
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var entries = notices.History.LoadNow().Entries;
        Assert.Contains(entries, e => e is { Kind: "spend", Title: "OpenRouter — key cap", Place: "$8.70 left · below $10.00" });
        Assert.Contains(entries, e => e is { Kind: "balance", Title: "OpenRouter — balance" });
        var file = File.ReadAllText(path);
        foreach (var marker in new[] { "HASH_MARKER", "MASKED_MARKER", "ACCOUNT_METADATA_MARKER", "RULE_MARKER", "BALANCE_RULE_MARKER", "TOPIC_MARKER" })
            Assert.DoesNotContain(marker, file, StringComparison.Ordinal);
    });

    [Fact]
    public Task AnUnwritableHistoryDoesNotChangeDeliveryAndTheTestAlertDoesNotRecord() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var folder = dirs.New();
        var notAFolder = Path.Combine(folder, "file");
        File.WriteAllText(notAFolder, "stop");
        var clock = new TestClock(Now);
        var window = SynchronizationContext.Current!;
        var notices = new MonitorNotices(Path.Combine(notAFolder, MonitorNotices.FileName), clock,
            action => window.Post(_ => action(), null));
        notices.Start(7);
        using var sender = new NtfySender(new MemorySecrets(), clock, new ClientHandler(_ => throw new HttpRequestException("ERROR_MARKER")));
        var channels = new Channels(popup: false, accepted: true, clock);
        var settings = new Settings { ToastEnabled = false, NtfyDefaultTopic = "TOPIC_MARKER" };
        var alerts = new AlertDelivery(() => settings, channels, sender);
        var account = new Account { Name = "Studio", Kind = new AccountKind.Remote(), DesktopAlerts = true, NtfyEnabled = true };
        Assert.Equal(1, alerts.Deliver([Sample()], account, out _, out _, a => notices.Watch(a, Plain)));
        Assert.NotNull(channels.WindowsId);
        await sender.Finish();
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        Assert.NotNull(notices.History.LoadNow().Problem);
        Assert.Equal(1, alerts.Deliver([Sample() with { Key = "test" }], account with { NtfyEnabled = false }));
        Assert.Null(channels.WindowsId);
    });

    [Fact]
    public async Task OnlyARealReturnRecreatesAClearedEntry()
    {
        var clock = new TestClock(Now);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var alert = Sample();
        var notice = notices.Watch(alert, Plain);
        notice.Show(alert);
        notice.Snooze(Now, TimeSpan.FromMinutes(15));
        await notices.History.ClearAsync();
        notice.Phone(true);
        Assert.Empty((await notices.History.Load()).Entries);

        notice.Show(alert with { Body = "87% used" });
        notice.Finish(PopupEnd.User);
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var entry = Assert.Single(notices.History.LoadNow().Entries);
        Assert.Equal(notice.Id, entry.Id);
        Assert.Equal("87% used", entry.Place);
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Closed], entry.Steps.Select(step => step.What).ToArray());
    }

    [Fact]
    public async Task APhoneResultDispatchedAfterQuitCannotRestartASnooze()
    {
        var queued = new Queue<Action>();
        var clock = new TestClock(Now);
        var notices = new MonitorNotices(null, clock, queued.Enqueue);
        var alert = Sample();
        var notice = notices.Watch(alert, Plain);
        notice.Show(alert);
        notice.Snooze(Now, TimeSpan.FromMinutes(15));
        notice.Phone(false);

        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        queued.Dequeue()();
        notice.Show(alert);
        notice.Copied();
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
        var entry = Assert.Single(notices.History.LoadNow().Entries);
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Snoozed, NoticeWhat.Interrupted], entry.Steps.Select(step => step.What).ToArray());
        Assert.Equal("quit", entry.Steps[^1].Code);
        Assert.Equal(NoticeOutcomeKind.Quiet, entry.Outcome(false).Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("UNRELATED_LABEL")]
    public async Task AKeyLikeDisplayNameIsReplacedAsAWhole(string? lastLabel)
    {
        var key = new OpenRouterKeyConfig
        {
            Id = "example", Source = KeySource.Managed, Nickname = "Studio sk-or-v1-example…TAIL_MARKER", LastLabel = lastLabel,
        };
        var alert = new Alert(OpenRouter.AlertAccountId, "OpenRouter", "or|rule|" + key.Id,
            $"OpenRouter — {key.DisplayName} cap", "4% left", AlertLevel.Warning);
        var notices = new MonitorNotices(null, new TestClock(Now));
        notices.Watch(alert, new([key], [])).Windows(true);
        var entry = Assert.Single((await notices.History.Load()).Entries);
        Assert.Equal("OpenRouter — key cap", entry.Title);
        Assert.Equal("4% left", entry.Place);
    }

    [Theory]
    [InlineData("spend|", "spend")]
    [InlineData("spendBurst", "spend")]
    [InlineData("session|", "limit")]
    public void SpendUsageAndSpendBurstsShareTheSpendKind(string key, string kind) =>
        Assert.Equal(kind, Plain.Entry(Sample() with { Key = key }, Guid.NewGuid()).Kind);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CopyRetiresAfterARecoveryOrALoginChange(bool changeLogin) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now);
        var account = new Account
        {
            Name = "Studio", Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude")), DesktopAlerts = true,
        };
        var snapshots = new Dictionary<Guid, UsageSnapshot?>();
        var checks = new KitStore(snapshots);
        var email = "first@example.invalid";
        var store = new AppStore(home, checks, checks, new MemorySecrets(), clock, () => [], _ => email) { Loaded = true };
        var notices = new MonitorNotices(null, clock, store: store);
        store.AccountChecked += notices.AccountChecked;
        await store.SetAccounts([account], []);
        await Poll(82);

        var alert = new Alert(account.Id, account.Name, "session|", "Studio — Session", "82% used", AlertLevel.Warning,
            new(82, 80, Now.AddHours(2)));
        var warning = notices.Watch(alert, Plain);
        warning.Show(alert);
        await Poll(96);
        var critical = alert with { Level = AlertLevel.Critical, Body = "96% used" };
        var next = notices.Watch(critical, Plain);
        next.Show(critical);
        Assert.NotNull(notices.Known(warning.Id));
        Assert.NotNull(notices.Known(next.Id));

        if (changeLogin) email = "second@example.invalid";
        else await Poll(50);
        await Poll(96);
        Assert.NotNull(store.CurrentAlert(alert, Now));
        Assert.Null(notices.Known(warning.Id));

        // A scheduled reminder that reappears does not bring its retired Copy action back.
        warning.Snooze(clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        warning.Show(alert);
        Assert.Null(notices.Known(warning.Id));
        await store.Stop();

        async Task Poll(int percent)
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            snapshots[account.Id] = new([new("session", percent, resetsAt: Now.AddHours(2))], null, clock.GetUtcNow());
            await store.Refresh(force: true);
        }
    });

    [Fact]
    public async Task QuitFlushIsBoundedWhileTheHistoryFileIsLocked()
    {
        using var dirs = new TestDirs();
        var file = Path.Combine(dirs.New(), MonitorNotices.FileName);
        var notices = new MonitorNotices(file, new TestClock(Now));
        notices.Start(7);
        Assert.True(await notices.Flush(Wait));
        using (File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            notices.Watch(Sample(), Plain).Windows(true);
            Assert.False(await notices.Flush(TimeSpan.FromMilliseconds(25)).WaitAsync(Wait));
        }
        Assert.True(await notices.Flush(Wait, PopupEnd.Quit));
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData("true", 7)]
    [InlineData("\"3\"", 7)]
    [InlineData("1.5", 7)]
    [InlineData("{}", 7)]
    [InlineData("-7", 1)]
    [InlineData("366", 365)]
    [InlineData("3", 3)]
    public void RetentionReadsOnlyWholeNumbers(string? raw, int days) =>
        Assert.Equal(days, MonitorNotices.Days(raw is null ? null : JsonNode.Parse(raw)));

    private static Alert Sample() => new(Guid.NewGuid(), "Studio", "session", "Studio — Session", "82% used", AlertLevel.Warning);

    private static string[] Steps(MonitorNotices notices, Guid id) =>
        notices.History.LoadNow().Entries.Single(e => e.Id == id).Steps.Select(step => step.What).ToArray();

    private static PopupQueue.Entry Entry(PopupQueue queue, MonitorNotices notices, Alert alert)
    {
        var entry = new PopupQueue.Entry(alert, PopupStyle.Capsule, completed: _ => { }, notice: notices.Watch(alert, Plain));
        queue.Enqueue(entry);
        return entry;
    }

    private sealed class Channels(bool popup, bool accepted, TimeProvider clock) : IAlertChannels
    {
        public Guid? PopupId { get; private set; }
        public Guid? WindowsId { get; private set; }
        public bool? Banner { get; private set; }

        public void PopUp(Alert alert, bool sound, Action<bool> completed) => Assert.Fail("Missing popup observer");
        public void Notify(Alert alert, bool banner) => Assert.Fail("Missing Windows observer");

        public void PopUp(Alert alert, bool sound, Action<bool> completed, IAlertDeliveryNotice? notice)
        {
            Assert.True(popup);
            var item = new PopupQueue.Entry(alert, PopupStyle.Capsule, sound, completed,
                Assert.IsType<MonitorNotices.AlertNotice>(notice));
            var queue = new PopupQueue(clock);
            queue.Enqueue(item);
            queue.Flush();
            item.Complete(shown: true);
            PopupId = item.Id;
        }

        public bool Notify(Alert alert, bool banner, IAlertDeliveryNotice? notice)
        {
            WindowsId = notice?.Id;
            Banner = banner;
            return accepted;
        }
    }
}
