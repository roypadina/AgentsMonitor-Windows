using AgentsMonitor.App;

namespace AgentsMonitor.Tests;

public sealed class PopupReminderTests
{
    [Fact]
    public Task AReminderCanReturnTwiceWithCurrentNumbersAndOneOriginalDelivery() => WpfHost.Run(async () =>
    {
        using var dirs = new TestDirs();
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        using var backend = MakeBackend(dirs.Home(), clock);
        var store = backend.Store;
        store.Settings = store.Settings with { OpenRouter = store.Settings.OpenRouter with { ManagementKeyConfigured = true } };
        var rule = new SpendRule { Kind = SpendRuleKind.Balance, Threshold = 10 };
        store.SpendRules = [rule];
        var start = Snapshot(5);
        store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(start));
        var original = Assert.Single(new AlertEngine().EvaluateSpendRules([rule], start, _ => "Sample", (_, _) => null, clock.GetUtcNow()));
        List<bool> completed = [];
        var entry = new PopupQueue.Entry(original, PopupStyle.Capsule, sound: true, completed: completed.Add);
        var id = entry.Id;
        var queue = new PopupQueue(clock);
        queue.Enqueue(entry);
        queue.Flush();
        var reminders = new PopupReminders(store, clock);

        try
        {
            await SnoozeAndWake(balance: 4);
            Assert.Equal("$4.00 left · below $10.00", entry.Alert.Body);
            await SnoozeAndWake(balance: 3);
            Assert.Equal("$3.00 left · below $10.00", entry.Alert.Body);
            Assert.Equal([true], completed);
        }
        finally { reminders.CancelAll(); }

        async Task SnoozeAndWake(int balance)
        {
            Assert.True(queue.Snooze(entry));
            Assert.Empty(queue.Items);
            var returned = new TaskCompletionSource<PopupQueue.Entry>(TaskCreationOptions.RunContinuationsAsynchronously);
            reminders.Later(entry, TimeSpan.Zero, item =>
            {
                queue.Enqueue(item);
                queue.Flush();
                returned.SetResult(item);
            });
            clock.Set(clock.GetUtcNow().AddMinutes(15));
            store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(Snapshot(balance)));

            var item = await returned.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Same(entry, item);
            Assert.Same(entry, Assert.Single(queue.Items));
            Assert.Equal(id, item.Id);
            Assert.False(item.Sound);
            Assert.Empty(queue.TakeSounds(new(item)));
            item.Complete(shown: true);
        }

        OpenRouterSnapshot Snapshot(int balance) => new([], new(15, 15 - balance), null, clock.GetUtcNow());
    });

    [Fact]
    public Task CancellingRemindersLeavesAQueuedWakeInert() => WpfHost.Run(async () =>
    {
        using var dirs = new TestDirs();
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        using var backend = MakeBackend(dirs.Home(), clock);
        var store = backend.Store;
        store.Settings = store.Settings with { OpenRouter = store.Settings.OpenRouter with { ManagementKeyConfigured = true } };
        var rule = new SpendRule { Kind = SpendRuleKind.Balance, Threshold = 10 };
        var snapshot = new OpenRouterSnapshot([], new(15, 10), null, clock.GetUtcNow());
        store.SpendRules = [rule];
        store.SetOpenRouterStateForTesting(new OpenRouterState.Ok(snapshot));
        var original = Assert.Single(new AlertEngine().EvaluateSpendRules([rule], snapshot, _ => "Sample", (_, _) => null, clock.GetUtcNow()));
        var cancelled = new PopupQueue.Entry(original, PopupStyle.Capsule);
        var next = new PopupQueue.Entry(original, PopupStyle.Capsule);
        var reminders = new PopupReminders(store, clock);
        var woke = new List<PopupQueue.Entry>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            reminders.Later(cancelled, TimeSpan.Zero, woke.Add);
            reminders.CancelAll();
            reminders.Later(next, TimeSpan.Zero, item =>
            {
                woke.Add(item);
                drained.SetResult();
            });
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Same(next, Assert.Single(woke));
        }
        finally { reminders.CancelAll(); }
    });

    [Fact]
    public void AnAlertArrivingAfterCloseAllFallsBackWithoutOpeningAPopup() => Sta.Run(() =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        using var backend = MakeBackend(home, new TestClock(DateTimeOffset.UnixEpoch));
        var shell = new Shell(backend, new Log(home), preview: true);
        using var kit = shell.Kit;
        shell.Popups.CloseAll();

        var alert = new Alert(Guid.NewGuid(), "Work", "session", "Work — Session", "85% used", AlertLevel.Warning);
        List<bool> completed = [];
        ((IAlertChannels)shell).PopUp(alert, sound: false, completed.Add);
        Assert.Equal([false], completed);
    });

    private static Backend MakeBackend(AppHome home, TimeProvider clock) =>
        new(home, Endpoints.Test(home, new("http://127.0.0.1:9/")), new MemorySecrets(), new Questions(), clock, new Log(home));
}
