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
    private readonly HashSet<PopupQueue.Entry> grouped = [];
    private DispatcherOperation? flush, update;
    private PopupQueue.Shown? showing;
    private PDPopup? single, preview;
    private PDPopupGroup? group;
    private FrameworkElement? anchor;
    private Window? window;
    private Quiet? quiet;
    private bool ending;

    public void PopUp(Alert alert, bool sound, Action<bool> completed)
    {
        if (ending || shell.IsEnding)
        {
            completed(false);
            return;
        }
        var welcome = Welcome();
        var style = alert.Style(AlertStylePage.Style(store.Settings, alert.Case));
        queue.Enqueue(new(alert, style, sound, completed));
        if (!welcome)
        {
            Stop();
            return;
        }
        // One refresh delivers its alerts in the same turn of the dispatcher.
        flush ??= Application.Current.Dispatcher.InvokeAsync(Flush, DispatcherPriority.Background);
    }

    public void Preview(AlertCase what, PopupStyle style)
    {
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
        };
        preview = PDPopup.Preview(content, queue.Seconds(new(item)));
    }

    public void CloseAll()
    {
        ending = true;
        Stop();
    }

    private void Stop()
    {
        flush?.Abort();
        update?.Abort();
        flush = update = null;
        queue.Clear();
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
            Stop();
            return;
        }
        if (!queue.Flush()) return;
        EndPreview();
        update?.Abort();
        Update();
    }

    private void RequestUpdate() => update ??=
        Application.Current.Dispatcher.InvokeAsync(Update, DispatcherPriority.Background);

    private void Update()
    {
        update = null;
        if (queue.Previewed is not null) return;
        var hovered = window?.IsMouseOver == true || group?.PointerOver == true;
        var target = queue.Target(showing, hovered);
        if (target is null)
        {
            CloseShown();
            return;
        }
        if (!Welcome())
        {
            Stop();
            return;
        }

        PopupQueue.Entry? newest = null;
        if (target != showing)
        {
            if (hovered) queue.Released(showing);
            CloseShown();
            try
            {
                showing = target;
                if (target.Single is { } item)
                {
                    var content = PopupStyles.Single(item.Alert, item.Style, shell.Clock.GetUtcNow(), OfferCopy(item));
                    Observe((FrameworkElement?)content.Body ?? content.Sign);
                    single = PDPopup.Show(content, queue.Seconds(target), reason => Closed(target, reason));
                }
                else
                {
                    var entries = queue.Items.Reverse().ToArray();
                    grouped.UnionWith(entries);
                    group = PDPopupGroup.Show("", entries.Select(Row), queue.Seconds(target), reason => Closed(target, reason), Count, PopupStyles.BlockWords);
                }
            }
            catch
            {
                var failed = anchor is null ? null : Window.GetWindow(anchor);
                if (failed is { IsVisible: true }) CompleteShown(target);
                Stop();
                failed?.Close();
                throw;
            }
        }
        else if (group is { } block)
        {
            foreach (var entry in queue.Items.Reverse())
                if (grouped.Add(entry))
                {
                    newest ??= entry;
                    block.Add(Row(entry), queue.Seconds(new(entry)));
                }
        }

        // The kit can queue a window it could not place. Let Windows take over instead.
        if (anchor?.IsVisible != true || Window.GetWindow(anchor) is not { IsVisible: true } actual)
        {
            Stop();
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
            foreach (var entry in grouped) entry.Complete(shown: true);
    }

    private PDPopupGroupRow Row(PopupQueue.Entry item) =>
        PopupStyles.Row(item.Alert, shell.Clock.GetUtcNow(), store.Settings.GroupAlwaysExpanded, () =>
        {
            queue.Dismiss(item);
            grouped.Remove(item);
            RequestUpdate();
        }, OfferCopy(item));

    private Action? OfferCopy(PopupQueue.Entry item) =>
        PopupCopy.Offer(item.Alert, item.ShownAt ??= shell.Clock.GetUtcNow(), shell.Clock,
            (alert, at, now) => store.CopyAlertPrompt(alert, at, now, UserPath.CommandPath), Clipboard.SetText);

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

    private void Closed(PopupQueue.Shown target, PDPopupCloseReason reason)
    {
        if (showing != target) return;
        if (target.Single is { } item)
        {
            queue.Dismiss(item);
            if (reason is PDPopupCloseReason.Answered or PDPopupCloseReason.Dismissed) queue.Released(target);
        }
        else queue.DismissBlock();
        CloseShown();
        RequestUpdate();
    }

    private void CloseShown()
    {
        showing = null;
        Observe(null);
        WatchWindow(null);
        grouped.Clear();
        single?.Close();
        group?.Close();
        single = null;
        group = null;
    }

    private void EndPreview()
    {
        preview?.Close();
        preview = null;
    }

    private bool Welcome()
    {
        if (quiet is null)
        {
            quiet = shell.Quiet;
            quiet.Changed += QuietChanged;
        }
        return quiet.PopUpWelcome;
    }

    private void QuietChanged()
    {
        if (quiet?.PopUpWelcome == false) Stop();
    }
}
