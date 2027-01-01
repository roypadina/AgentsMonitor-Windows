using AgentsMonitor.App;

namespace AgentsMonitor.Tests;

public sealed class PopupQueueTests
{
    [Fact]
    public void OneAlertUsesItsStyleAndTwoUseTheBlock()
    {
        var first = Entry();
        var second = Entry();
        var single = new PopupQueue.Shown(first);
        var block = PopupQueue.Shown.Block;
        Assert.Null(PopupQueue.Target([], null, held: false));
        Assert.Equal(single, PopupQueue.Target([first], null, held: false));
        Assert.Equal(block, PopupQueue.Target([first, second], single, held: false));
        Assert.Equal(single, PopupQueue.Target([first, second], single, held: true));
        Assert.Equal(block, PopupQueue.Target([second], block, held: true));
        Assert.Equal(new(second), PopupQueue.Target([second], block, held: false));
        Assert.Equal(new(second), PopupQueue.Target([second], single, held: true));
        Assert.Null(PopupQueue.Target([], block, held: true));
    }

    [Theory]
    [InlineData(AlertLevel.Warning, 4)]
    [InlineData(AlertLevel.Critical, 8)]
    public void AFlushStartsTheClock(AlertLevel level, int duration)
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var entry = Entry(level);
        queue.Enqueue(entry);
        clock.Advance(2);
        Assert.Null(queue.Target(null, held: false));
        Assert.True(queue.Flush());
        Assert.False(queue.Flush());
        Assert.Equal(clock.GetUtcNow().AddSeconds(duration), entry.Deadline);
        Assert.Equal(duration, queue.Seconds(new(entry)));
    }

    [Fact]
    public void ABlockKeepsItsLatestDeadlineAndGetsTimeAfterHover()
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var warning = Entry();
        var critical = Entry(AlertLevel.Critical);
        queue.Enqueue(warning);
        queue.Flush();
        clock.Advance(1);
        queue.Enqueue(critical);
        queue.Flush();
        var block = PopupQueue.Shown.Block;
        Assert.Equal(8, queue.Seconds(block));

        clock.Advance(4);
        queue.Released(block);
        Assert.Equal(2, queue.Seconds(new(warning)));
        Assert.Equal(4, queue.Seconds(block));
        clock.Advance(10);
        queue.Released(block);
        Assert.Equal(2, queue.Seconds(block));

        queue.DismissBlock();
        Assert.Null(queue.Target(block, held: true));
    }

    [Fact]
    public void LeavingASingleGivesItTwoSecondsAndLetsAWaitingAlertJoin()
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var first = Entry(AlertLevel.Critical);
        var second = Entry();
        queue.Enqueue(first);
        queue.Flush();
        var single = new PopupQueue.Shown(first);
        queue.Enqueue(second);
        queue.Flush();
        Assert.Equal(single, queue.Target(single, held: true));
        queue.Released(single);
        Assert.Equal(2, queue.Seconds(single));
        Assert.Equal(PopupQueue.Shown.Block, queue.Target(single, held: false));
        Assert.Equal(4, queue.Seconds(PopupQueue.Shown.Block));

        queue.Dismiss(first);
        Assert.Equal(new(second), queue.Target(single, held: true));
    }

    [Fact]
    public void PreviewIsAloneReplacedByTheNextAndEndedByARealBatch()
    {
        var queue = new PopupQueue(new Clock());
        var first = Entry();
        var second = Entry();
        var sample = Entry(AlertLevel.Critical);
        queue.Enqueue(first);
        queue.Flush();

        queue.Preview(sample);
        Assert.Equal(new(sample), queue.Target(new(first), held: true));
        Assert.Equal(8, queue.Seconds(new(sample)));
        queue.Preview(second);
        Assert.Equal(new(second), queue.Target(new(sample), held: true));
        queue.Dismiss(second);
        Assert.Equal(new(first), queue.Target(null, held: false));

        queue.Preview(sample);
        queue.Enqueue(second);
        queue.Flush();
        Assert.Null(queue.Previewed);
        Assert.Equal(PopupQueue.Shown.Block, queue.Target(null, held: false));

        queue.Enqueue(Entry());
        queue.Clear();
        Assert.False(queue.Flush());
        Assert.Empty(queue.Items);
    }

    [Fact]
    public void SoundIsTakenOnceForEachBatchWhenItCanBeShown()
    {
        var queue = new PopupQueue(new Clock());
        var warning = Entry(sound: true);
        queue.Enqueue(warning);
        queue.Flush();
        queue.Enqueue(Entry(AlertLevel.Critical, sound: true));
        queue.Enqueue(Entry(sound: true));
        queue.Flush();
        queue.Enqueue(Entry(AlertLevel.Critical));
        queue.Enqueue(Entry(sound: true));
        queue.Flush();

        Assert.Equal([AlertCase.Warning], queue.TakeSounds(new(warning)));
        Assert.Empty(queue.TakeSounds(new(warning)));
        Assert.Equal([AlertCase.Critical, AlertCase.Warning], queue.TakeSounds(PopupQueue.Shown.Block));
        Assert.Empty(queue.TakeSounds(PopupQueue.Shown.Block));

        var dismissed = Entry(sound: true);
        queue.Enqueue(dismissed);
        queue.Flush();
        queue.Dismiss(dismissed);
        Assert.Empty(queue.TakeSounds(PopupQueue.Shown.Block));
    }

    [Fact]
    public void DismissingABlockAlsoClearsTheAlertsBehindTheVisibleRows()
    {
        var queue = new PopupQueue(new Clock());
        for (var i = 0; i < 7; i++) queue.Enqueue(Entry(sound: true));
        queue.Flush();
        queue.DismissBlock();
        Assert.Empty(queue.Items);
        Assert.Empty(queue.TakeSounds(PopupQueue.Shown.Block));
    }

    [Fact]
    public void SnoozedEntryReturnsWithItsIdentityAndNoSoundOrSecondDelivery()
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var completed = new List<bool>();
        var warning = Entry(sound: true, completed: completed.Add);
        var id = warning.Id;
        queue.Enqueue(warning);
        queue.Flush();
        Assert.True(queue.Snooze(warning));
        Assert.False(queue.Snooze(warning));
        Assert.Empty(queue.Items);
        Assert.Equal([true], completed);

        warning.BeginReminder(clock.GetUtcNow());
        clock.Advance(900);
        var critical = Entry(AlertLevel.Critical, sound: true);
        queue.Enqueue(critical);
        Assert.True(warning.RefreshReminder((original, _) => original with { Body = "97% used" }, _ => PopupStyle.Meter));
        queue.Enqueue(warning);
        queue.Flush();

        Assert.Same(warning, queue.Items[1]);
        Assert.Equal(id, queue.Items[1].Id);
        Assert.Equal("97% used", warning.Alert.Body);
        Assert.Equal(AlertLevel.Warning, warning.Alert.Level);
        Assert.False(warning.Sound);
        Assert.Equal([AlertCase.Critical], queue.TakeSounds(PopupQueue.Shown.Block));
        warning.Complete(shown: true);
        queue.Clear();
        Assert.Equal([true], completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearingAnUnseenReminderRetriesOnceWhetherPendingOrHeldBack(bool flushed)
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var first = Entry();
        var reminder = Entry();
        var original = reminder.Alert;
        var snoozedAt = clock.GetUtcNow();
        var retries = 0;
        queue.Enqueue(first);
        queue.Flush();
        reminder.BeginReminder(snoozedAt);
        reminder.AwaitPresentation(() => retries++);
        queue.Enqueue(reminder);
        if (flushed)
        {
            queue.Flush();
            Assert.Equal(new(first), queue.Target(new(first), held: true));
        }

        queue.Clear();
        queue.Clear();
        Assert.Equal(1, retries);
        clock.Advance(60);
        queue.Enqueue(reminder);
        queue.Flush();
        reminder.AwaitPresentation(() => retries++);
        Assert.Equal(new(reminder), queue.Target(null, false, item => item.RefreshReminder((alert, since) =>
        {
            Assert.Same(original, alert);
            Assert.Equal(snoozedAt, since);
            return alert with { Body = "90% used" };
        }, _ => PopupStyle.Meter)));
        reminder.Complete(shown: true);
        queue.Clear();
        Assert.Equal(1, retries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReturningReminderIsCheckedAgainWhenItCanBeShown(bool stillApplies)
    {
        var clock = new Clock();
        var queue = new PopupQueue(clock);
        var first = Entry();
        var reminder = Entry();
        var original = reminder.Alert;
        var snoozedAt = clock.GetUtcNow();
        var retries = 0;
        reminder.BeginReminder(snoozedAt);
        clock.Advance(900);
        Assert.True(reminder.RefreshReminder((_, _) => original with { Body = "90% used" }, _ => PopupStyle.Meter));
        reminder.AwaitPresentation(() => retries++);
        queue.Enqueue(first);
        queue.Enqueue(reminder);
        queue.Flush();
        var checks = 0;
        bool Recheck(PopupQueue.Entry item) => item.RefreshReminder((alert, since) =>
        {
            checks++;
            Assert.Same(original, alert);
            Assert.Equal(snoozedAt, since);
            return stillApplies ? alert with { Body = "94% used" } : null;
        }, _ => PopupStyle.Meter);

        Assert.Equal(new(first), queue.Target(new(first), held: true, Recheck));
        Assert.Equal(0, checks);
        clock.Advance(60);
        Assert.Equal(stillApplies ? PopupQueue.Shown.Block : new(first), queue.Target(new(first), held: false, Recheck));
        Assert.Equal(1, checks);
        if (stillApplies) Assert.Equal("94% used", reminder.Alert.Body);
        else
        {
            Assert.DoesNotContain(reminder, queue.Items);
            queue.Clear();
            Assert.Equal(0, retries);
        }
    }
    [Fact]
    public void ClearingAtQuitFallsBackOnceForEveryUnshownAlert()
    {
        var queue = new PopupQueue(new Clock());
        List<(string, bool)> completed = [];
        var first = Entry(completed: shown => completed.Add(("first", shown)));
        var waiting = Entry(completed: shown => completed.Add(("waiting", shown)));
        var pending = Entry(completed: shown => completed.Add(("pending", shown)));
        var sample = Entry(completed: shown => completed.Add(("sample", shown)));
        queue.Enqueue(first);
        queue.Flush();
        first.Complete(shown: true);
        queue.Enqueue(waiting);
        queue.Flush();
        Assert.Equal(new(first), queue.Target(new(first), held: true));
        queue.Enqueue(pending);
        queue.Preview(sample);

        queue.Clear();
        queue.Clear();

        Assert.Equal([("first", true), ("waiting", false), ("pending", false)], completed);
        Assert.Empty(queue.Items);
        Assert.Null(queue.Previewed);
        Assert.False(queue.Flush());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosingAnUnseenWindowFallsBackOnce(bool block)
    {
        var queue = new PopupQueue(new Clock());
        List<bool> completed = [];
        var entry = Entry(completed: completed.Add);
        queue.Enqueue(entry);
        queue.Flush();
        if (block) queue.DismissBlock();
        else queue.Dismiss(entry);
        queue.Clear();
        Assert.Equal([false], completed);
    }

    private static PopupQueue.Entry Entry(AlertLevel level = AlertLevel.Warning, bool sound = false, Action<bool>? completed = null) =>
        new(new(Guid.NewGuid(), "Work", "session", "Work — Session", "85% used", level), PopupStyle.Capsule, sound, completed);

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }
}
