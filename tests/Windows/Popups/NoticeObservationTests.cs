using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using AgentsMonitor.App;
using AgentsMonitor.Platform;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class NoticeObservationTests
{
    [Theory]
    [InlineData(1, PopupRestriction.Away)]
    [InlineData(2, PopupRestriction.Busy)]
    [InlineData(3, PopupRestriction.FullScreen)]
    [InlineData(4, PopupRestriction.Presentation)]
    [InlineData(5, null)]
    [InlineData(6, PopupRestriction.QuietTime)]
    [InlineData(7, PopupRestriction.Windows)]
    public void QuietKeepsTheReportedReason(int state, PopupRestriction? reason)
    {
        Assert.Equal(reason, Quiet.RestrictionFor(0, state));
        Assert.Null(Quiet.RestrictionFor(-1, state));
    }

    [Fact]
    public async Task OnlyAPromptThatReachedTheClipboardIsRecorded()
    {
        var at = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(at);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var alert = new Alert(Guid.NewGuid(), "Studio", "session", "Studio — Session", "82% used", AlertLevel.Warning);
        var notice = notices.Watch(alert, new([], []));
        notice.Show(alert);
        string? prompt = null;
        var busy = false;
        var copy = PopupCopy.Offer(alert, at, clock, (_, _, _) => prompt, _ =>
        {
            if (busy) throw new ExternalException();
        }, notice.Copied);
        Assert.NotNull(copy);
        copy();
        prompt = "Made-up prompt";
        busy = true;
        Assert.Throws<ExternalException>(copy);
        busy = false;
        copy();
        notice.Finish(PopupEnd.User);
        Assert.True(await notices.Flush(TimeSpan.FromSeconds(5), PopupEnd.Quit));
        var entry = Assert.Single(notices.History.LoadNow().Entries);
        Assert.Equal([NoticeWhat.Shown, NoticeWhat.Acted, NoticeWhat.Closed], entry.Steps.Select(step => step.What).ToArray());
        Assert.Equal("copied", entry.Steps[1].Code);
        Assert.Null(entry.Text);
    }

    [Fact]
    public Task HistoryCopyRechecksTheAlertAndTheExactPrompt() => WpfHost.Run(async () =>
    {
        using var scene = Scenes.Load();
        var store = scene.Store;
        var at = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(at);
        var notices = new MonitorNotices(null, clock);
        notices.Start(7);
        var account = new Account { Name = "Studio", Kind = new AccountKind.Remote(), DesktopAlerts = true };
        typeof(AppStore).GetProperty(nameof(store.Accounts))!.SetValue(store, (Seq<Account>)[account]);

        var reset = at.AddHours(2);
        Usage(82);
        var alert = new Alert(account.Id, account.Name, "session|", "Studio — Session", "82% used", AlertLevel.Warning,
            new(82, 80, reset));
        var notice = notices.Watch(alert, new([], []));
        notice.Show(alert);
        var clipboard = new List<string>();
        var before = Assert.Single(Live(notice.Id).Buttons!);

        notice.Snooze(at, TimeSpan.FromMinutes(15));
        notice.Show(alert with { Body = "87% used" });
        var fresh = Assert.Single(Live(notice.Id).Buttons!);
        Assert.NotEqual(before.Stamp, fresh.Stamp);
        before.Run!();
        Assert.Empty(clipboard);
        fresh.Run!();
        Assert.Contains("87% used", Assert.Single(clipboard), StringComparison.Ordinal);

        Usage(50);
        var over = Live(notice.Id);
        Assert.Null(over.Buttons);
        Assert.Null(over.Why);
        fresh.Run!();
        Assert.Single(clipboard);

        Usage(82);
        var next = notices.Watch(alert, new([], []));
        next.Show(alert);
        Assert.Null(Live(notice.Id).Buttons);
        Assert.Single(Live(next.Id).Buttons!);
        Assert.True(await notices.Flush(TimeSpan.FromSeconds(5), PopupEnd.Quit));
        Assert.Contains(notices.History.LoadNow().Entries.Single(e => e.Id == notice.Id).Steps, s => s.Code == "copied");

        NoticeLive Live(Guid id) => NotificationHistory.AlertLive(id, notices, store, clock, _ => false, clipboard.Add);

        void Usage(int percent)
        {
            var sample = new UsageSnapshot([new("session", percent, resetsAt: reset)], null, at);
            var states = ImmutableDictionary<Guid, AccountState>.Empty.Add(account.Id, new AccountState.Ok(sample));
            typeof(AppStore).GetProperty(nameof(store.States))!.SetValue(store, states);
        }
    });

    [Fact]
    public Task StartingAndClosingAPreviewReloadsHistoryWithoutWriting() => WpfHost.Run(async () =>
    {
        using var scene = Scenes.Load();
        var feed = new NoticeFeed(scene.Shell.Notices.History);
        var redrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        feed.Changed += () => redrawn.TrySetResult();
        feed.Reload();
        await redrawn.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scene.Shell.Popups.PreviewChanged += feed.Reload;

        var offscreen = typeof(PDPopup).GetProperty("Offscreen", BindingFlags.Static | BindingFlags.NonPublic)!;
        Action<PDPopup, FrameworkElement, Rect> place = (_, _, _) => { };
        offscreen.SetValue(null, (new Rect(0, 0, 1200, 900), place));
        try
        {
            redrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            scene.Shell.Popups.Preview(AlertCase.Warning, PopupStyle.Capsule);
            await redrawn.Task.WaitAsync(TimeSpan.FromSeconds(5));

            redrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            scene.Shell.Popups.CloseAll();
            await redrawn.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(feed.Loaded.Entries);
        }
        finally
        {
            scene.Shell.Popups.CloseAll();
            offscreen.SetValue(null, null);
        }
    });

}
