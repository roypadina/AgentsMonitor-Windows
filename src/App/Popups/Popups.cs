using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using AgentsMonitor.Platform;
using PadinaDesign;

namespace AgentsMonitor.App;

internal sealed class Popups(AppStore store, Shell shell)
{
    private readonly PopupQueue queue = new(shell.Clock);
    private readonly PopupReminders reminders = new(store, shell.Clock);
    private readonly Dictionary<PopupQueue.Entry, FrameworkElement> grouped = [];
    private DispatcherOperation? flush, update;
    private PopupQueue.Shown? showing;
    private PDPopup? single, preview;
    private PDPopupGroup? group;
    private PDPopupSpot? spot;
    private DispatcherTimer? dragWait;
    private FrameworkElement? anchor;
    private Window? window;
    private Quiet? quiet;
    private bool ending;
    private PopupEnd? hold;
    internal bool IsShowing(Guid id) => preview is null && anchor?.IsVisible == true && window?.IsVisible == true &&
        (showing?.Single?.Id == id || grouped.Keys.Any(entry => entry.Id == id && !entry.IsReminder));

    internal event Action? PreviewChanged;

    private bool MenuIsOpen => single?.MenuIsOpen == true || group?.MenuIsOpen == true;

    public void PopUp(Alert alert, bool sound, Action<bool> completed, MonitorNotices.AlertNotice? notice = null)
    {
        if (ending || shell.IsEnding)
        {
            notice?.Finish(PopupEnd.Quit);
            completed(false);
            return;
        }
        var welcome = Welcome();
        var style = alert.Style(AlertStylePage.Style(store.Settings, alert.Case));
        var item = new PopupQueue.Entry(alert, style, sound, completed, notice);
        if (!welcome)
        {
            queue.Enqueue(item);
            Stop(hold ?? PopupEnd.Quiet);
            return;
        }
        Enqueue(item);
    }

    private void Enqueue(PopupQueue.Entry item)
    {
        queue.Enqueue(item);
        // One refresh delivers its alerts in the same turn of the dispatcher.
        flush ??= Application.Current.Dispatcher.InvokeAsync(Flush, DispatcherPriority.Background);
    }

    public void Preview(AlertCase what, PopupStyle style)
    {
        if (ending || shell.IsEnding) return;
        if (single is { MenuIsOpen: true } popup)
        {
            popup.WhenFree(() => { if (single == popup) Preview(what, style); });
            return;
        }
        if (group is { MenuIsOpen: true } block)
        {
            block.WhenFree(() => { if (group == block) Preview(what, style); });
            return;
        }
        var critical = what == AlertCase.Critical;
        var percent = critical ? 95 : 80;
        var alert = new Alert(Guid.NewGuid(), "Claude", "preview", critical ? "Claude — Week" : "Claude — Session",
            critical ? "95% used" : "80% used", critical ? AlertLevel.Critical : AlertLevel.Warning,
            new(percent, percent, shell.Clock.GetUtcNow().AddSeconds(critical ? 213_000 : 4_350)));
        var item = new PopupQueue.Entry(alert, alert.Style(style));
        queue.Preview(item);
        var content = PopupStyles.Single(alert, item.Style, shell.Clock.GetUtcNow());
        var element = (FrameworkElement?)content.Body ?? content.Sign;
        element.Unloaded += (_, _) =>
        {
            if (queue.Previewed != item) return;
            queue.Dismiss(item);
            preview = null;
            RequestUpdate();
            RefreshHistoryAfterPreview();
        };
        preview = PDPopup.Preview(content, queue.Seconds(new(item)));
        RefreshHistoryAfterPreview();
    }

    public void CloseAll()
    {
        ending = true;
        reminders.CancelAll();
        Stop(PopupEnd.Quit);
    }

    private void Stop(PopupEnd reason)
    {
        flush?.Abort();
        update?.Abort();
        flush = update = null;
        queue.Clear(reason);
        ForgetSpot();
        if (quiet is not null) quiet.Changed -= QuietChanged;
        quiet = null;
        EndPreview();
        CloseShown();
    }

    private void Flush()
    {
        flush = null;
        if (!Welcome())
        {
            Stop(hold ?? PopupEnd.Quiet);
            return;
        }
        if (!queue.Flush()) return;
        if (preview is { } sample)
        {
            // The kit waits until a sample can be replaced, even when the real alert arrives mid-drag.
            sample.WhenFree(() =>
            {
                if (preview != sample) return;
                EndPreview();
                RequestUpdate();
            });
            return;
        }
        update?.Abort();
        Update();
    }

    private void RequestUpdate() => update ??=
        Application.Current.Dispatcher.InvokeAsync(Update, DispatcherPriority.Background);

    private void Update()
    {
        update = null;
        if (preview is not null || queue.Previewed is not null || MenuIsOpen) return;
        if (spot?.IsDragging == true)
        {
            WaitForDrop();
            return;
        }
        var hovered = window?.IsMouseOver == true || group?.PointerOver == true;
        var target = queue.Target(showing, hovered);
        if (target is not null)
        {
            if (!Welcome())
            {
                Stop(hold ?? PopupEnd.Quiet);
                return;
            }
            target = queue.Target(showing, hovered, item => grouped.ContainsKey(item) || reminders.Refresh(item));
        }
        if (target is null)
        {
            ForgetSpot();
            CloseShown();
            return;
        }

        PopupQueue.Entry? newest = null;
        if (target != showing)
        {
            if (hovered) queue.Released(showing);
            CloseShown();
            spot ??= new PDPopupSpot();
            try
            {
                showing = target;
                if (target.Single is { } item)
                {
                    var content = PopupStyles.Single(item.Alert, item.Style, shell.Clock.GetUtcNow(), OfferCopy(item), SnoozeButton(item));
                    Observe((FrameworkElement?)content.Body ?? content.Sign);
                    single = PDPopup.Show(content, queue.Seconds(target), reason => Closed(target, reason), spot: spot);
                }
                else
                {
                    var entries = queue.Items.Reverse().ToArray();
                    group = PDPopupGroup.Show("", entries.Select(Row), queue.Seconds(target), reason => Closed(target, reason),
                        Count, PopupStyles.BlockWords, spot: spot);
                }
            }
            catch
            {
                var failed = anchor is null ? null : Window.GetWindow(anchor);
                if (failed is { IsVisible: true }) CompleteShown(target);
                Stop(PopupEnd.Error);
                failed?.Close();
                throw;
            }
        }
        else if (group is { } block)
        {
            foreach (var entry in queue.Items.Reverse())
                if (!grouped.ContainsKey(entry))
                {
                    newest ??= entry;
                    block.Add(Row(entry), queue.Seconds(new(entry)));
                }
        }

        // The kit can queue a window it could not place. Let Windows take over instead.
        if (anchor?.IsVisible != true || Window.GetWindow(anchor) is not { IsVisible: true } actual)
        {
            Stop(quiet?.Restriction is { } restriction ? EndFor(restriction) :
                Quiet.HasDisplay ? PopupEnd.NoPlacement : PopupEnd.NoDisplay);
            return;
        }
        if (window != actual) WatchWindow(actual);
        CompleteShown(target);

        if (newest is not null)
        {
            var content = newest.Alert.Popup(shell.Clock.GetUtcNow());
            var announcement = $"{queue.Items.Count} alerts. {content.AccessibilityLabel}";
            UIElementAutomationPeer.CreatePeerForElement(actual)?.RaiseNotificationEvent(
                AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, announcement, "alerts");
        }
        foreach (var sound in queue.TakeSounds(target))
            AlertSounds.Play(sound);
    }

    private void CompleteShown(PopupQueue.Shown target)
    {
        if (target.Single is { } shown) shown.Complete(shown: true);
        else
            // The block represents these alerts, including any grouped under "+N more".
            foreach (var (entry, sign) in grouped)
                if (!entry.IsReminder || sign.IsVisible) entry.Complete(shown: true);
        if (group is { } block && grouped.Keys.Any(entry => entry.IsReminder))
            Application.Current.Dispatcher.InvokeAsync(() => CompleteReminderRows(block), DispatcherPriority.Background);
    }

    private void CompleteReminderRows(PDPopupGroup block)
    {
        if (group != block || MenuIsOpen) return;
        if (spot?.IsDragging == true)
        {
            WaitForDrop();
            return;
        }
        var retry = false;
        foreach (var (entry, sign) in grouped)
        {
            if (!entry.IsReminder) continue;
            if (sign.IsVisible) entry.Complete(shown: true);
            else
            {
                queue.Dismiss(entry);
                retry = true;
            }
        }
        if (!retry) return;

        // Rows behind "+N more" have not been seen. Try them again with fresh numbers.
        if (queue.Items.Count == 0) ForgetSpot();
        CloseShown();
        RequestUpdate();
    }

    private PDPopupGroupRow Row(PopupQueue.Entry item)
    {
        var row = PopupStyles.Row(item.Alert, shell.Clock.GetUtcNow(), store.Settings.GroupAlwaysExpanded, () =>
        {
            if (item.IsReminder) item.Complete(shown: true);
            queue.Dismiss(item, PopupEnd.User);
            grouped.Remove(item);
            if (queue.Items.Count == 0) ForgetSpot();
            RequestUpdate();
        }, OfferCopy(item), SnoozeButton(item));
        grouped.Add(item, row.Sign);
        return row;
    }

    private PDButton? SnoozeButton(PopupQueue.Entry item) => CopyForAgent.Offers(item.Alert)
        ? PopupStyles.SnoozeButton(time => Snooze(item, time), (from, choices) =>
        {
            if (showing?.Single == item) single?.OpenMenu(from, choices, MenuClosed);
            else if (grouped.ContainsKey(item)) group?.OpenMenu(from, choices, MenuClosed);
        })
        : null;

    private void MenuClosed()
    {
        if (showing is null) return;
        queue.Released(showing);
        RequestUpdate();
    }

    private void Snooze(PopupQueue.Entry item, TimeSpan time)
    {
        if (ending || shell.IsEnding || !queue.Snooze(item)) return;
        reminders.Later(item, time, Wake);
        if (queue.Items.Count == 0) ForgetSpot();
        // The kit owns each row's removal. Rebuild from the remaining entries at the same spot.
        CloseShown();
        RequestUpdate();
    }

    private void Wake(PopupQueue.Entry item)
    {
        if (ending || shell.IsEnding) return;
        // A reminder has no Windows notification to fall back on. On a locked PC or in full screen it waits while it still applies.
        if (!Welcome())
        {
            Retry();
            return;
        }
        item.AwaitPresentation(Retry);
        Enqueue(item);

        void Retry()
        {
            if (!ending && !shell.IsEnding) reminders.Retry(item, Wake);
        }
    }

    private Action? OfferCopy(PopupQueue.Entry item) =>
        PopupCopy.Offer(item.Alert, item.ShownAt ??= shell.Clock.GetUtcNow(), shell.Clock,
            (alert, at, now) => store.CopyAlertPrompt(alert, at, now, UserPath.CommandPath), Clipboard.SetText, item.Notice is { } notice ? notice.Copied : null);

    private PDPill Count(int count)
    {
        var level = queue.Items.Any(item => item.Alert.Case == AlertCase.Critical) ? AlertCase.Critical : AlertCase.Warning;
        var pill = PopupStyles.Count(count, level);
        Observe(pill);
        return pill;
    }

    private void Observe(FrameworkElement? element)
    {
        if (anchor is not null) anchor.IsVisibleChanged -= VisibilityChanged;
        anchor = element;
        if (anchor is not null) anchor.IsVisibleChanged += VisibilityChanged;
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RequestUpdate();

    private void WatchWindow(Window? actual)
    {
        if (window is not null) window.MouseLeave -= Released;
        window = actual;
        if (window is not null) window.MouseLeave += Released;
    }

    private void Released(object sender, System.Windows.Input.MouseEventArgs e)
    {
        queue.Released(showing);
        RequestUpdate();
    }

    private void WaitForDrop()
    {
        if (dragWait is not null) return;
        // The spot also ends drags on capture loss, when the window may get no button-up event.
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        dragWait = timer;
        timer.Tick += (_, _) =>
        {
            if (spot?.IsDragging == true) return;
            timer.Stop();
            dragWait = null;
            queue.Released(showing);
            RequestUpdate();
        };
        timer.Start();
    }

    private void ForgetSpot()
    {
        dragWait?.Stop();
        dragWait = null;
        spot = null;
    }

    private void Closed(PopupQueue.Shown target, PDPopupCloseReason reason)
    {
        if (showing != target) return;
        var end = reason switch
        {
            PDPopupCloseReason.Answered or PDPopupCloseReason.Dismissed => PopupEnd.User,
            PDPopupCloseReason.TimedOut => PopupEnd.Timer,
            _ => shell.IsEnding ? PopupEnd.Quit : PopupEnd.Timer,
        };
        if (target.Single is { } item)
        {
            queue.Dismiss(item, end);
            if (reason is PDPopupCloseReason.Answered or PDPopupCloseReason.Dismissed) queue.Released(target);
        }
        else queue.DismissBlock(end);
        if (queue.Items.Count == 0) ForgetSpot();
        CloseShown();
        RequestUpdate();
    }

    private void CloseShown()
    {
        showing = null;
        Observe(null);
        WatchWindow(null);
        grouped.Clear();
        var popup = single;
        var block = group;
        single = null;
        group = null;
        popup?.Close();
        block?.Close();
    }

    private void EndPreview()
    {
        var sample = preview;
        preview = null;
        if (sample is null) return;
        sample.Close();
        RefreshHistoryAfterPreview();
    }

    private void RefreshHistoryAfterPreview()
    {
        // The kit restores the hidden popup in a background layout pass.
        if (PreviewChanged is not null)
            Application.Current.Dispatcher.InvokeAsync(() => PreviewChanged?.Invoke(), DispatcherPriority.ContextIdle);
    }

    private bool Welcome()
    {
        if (quiet is null)
        {
            quiet = shell.Quiet;
            quiet.Changed += QuietChanged;
        }
        hold = quiet.Restriction is { } restriction ? EndFor(restriction) : null;
        return hold is null;
    }

    private void QuietChanged()
    {
        if (quiet?.Restriction is { } restriction) Stop(EndFor(restriction));
    }

    private static PopupEnd EndFor(PopupRestriction restriction) => restriction switch
    {
        PopupRestriction.Locked => PopupEnd.Locked,
        PopupRestriction.FullScreen => PopupEnd.FullScreen,
        _ => PopupEnd.Quiet,
    };
}

/// <summary>Snoozes live only in this run, including while the desktop temporarily holds pop-ups back.</summary>
internal sealed class PopupReminders(AppStore store, TimeProvider clock)
{
    private readonly PDSnoozes snoozes = new(clock);

    public void Later(PopupQueue.Entry item, TimeSpan time, Action<PopupQueue.Entry> wake)
    {
        var at = clock.GetUtcNow();
        item.BeginReminder(at);
        Schedule(item, time, wake);
        item.Notice?.Snooze(at, time);
    }

    public void Retry(PopupQueue.Entry item, Action<PopupQueue.Entry> wake) => Schedule(item, TimeSpan.FromMinutes(1), wake);

    public bool Refresh(PopupQueue.Entry item) => item.RefreshReminder(
        (alert, snoozedAt) => store.CurrentAlert(alert, snoozedAt),
        current => current.Style(AlertStylePage.Style(store.Settings, current.Case)));

    private void Schedule(PopupQueue.Entry item, TimeSpan time, Action<PopupQueue.Entry> wake) =>
        snoozes.Later(item.Id.ToString("N"), time, () => { if (Refresh(item)) wake(item); });

    public void CancelAll() => snoozes.CancelAll();
}
