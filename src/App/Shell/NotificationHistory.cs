using System.Security.Cryptography;
using System.Text;
using System.Windows;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>Opens the kit's history and resolves the alert actions against the current store.</summary>
internal sealed class NotificationHistory(Shell shell)
{
    public const string Title = "Notification History";
    public const string Shortcut = "Ctrl+H";
    private NoticeHistoryWindow? window;
    private NoticeHistoryPage? page;

    public void Open()
    {
        shell.ClosePanel();
        shell.Kit.MakeWay();
        if (window is null)
        {
            var feed = new NoticeFeed(shell.Notices.History);
            page = Page(feed, () => shell.NoticeDays, Live);
            window = new NoticeHistoryWindow(page);
            shell.Store.Changed += feed.Reload;
            shell.Popups.PreviewChanged += feed.Reload;
            window.Closed += (_, _) =>
            {
                shell.Store.Changed -= feed.Reload;
                shell.Popups.PreviewChanged -= feed.Reload;
                (window, page) = (null, null);
            };
        }
        window.Bring();
    }

    public void DaysChanged() => page?.DaysChanged();

    private NoticeLive Live(NoticeEntry entry) => entry.Kind == "update"
        ? NoticeUpdates.Live(entry, shell.Kit.Updater)
        : AlertLive(entry.Id, shell.Notices, shell.Store, shell.Clock, shell.Popups.IsShowing, Clipboard.SetText);

    internal static NoticeLive AlertLive(Guid id, MonitorNotices notices, AppStore store, TimeProvider clock,
        Func<Guid, bool> showing, Action<string> clipboard)
    {
        var visible = showing(id);
        if (Current() is not { } subject) return new(Showing: visible);
        var stamp = Stamp(subject);
        return new([new("copy", PopupCopy.Label, Copy, PDGlyph.Copy, PopupCopy.Tip, Prominent: true, Stamp: stamp)], Showing: visible);

        string? Current()
        {
            if (notices.Known(id) is not { } known || !CopyForAgent.Offers(known.Alert)) return null;
            var now = clock.GetUtcNow();
            return store.CurrentAlert(known.Alert, known.At, now) is null
                ? null : store.CopyAlertPrompt(known.Alert, known.At, now, UserPath.CommandPath);
        }

        void Copy()
        {
            if (Current() is not { } prompt || Stamp(prompt) != stamp) return;
            PopupCopy.OfferPrompt(() => prompt, clipboard, () => notices.Copied(id))();
        }

        static string Stamp(string prompt) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt)));
    }

    internal static NoticeHistoryPage Page(NoticeFeed feed, Func<int> days, Func<NoticeEntry, NoticeLive>? live = null) =>
        new(feed, new()
        {
            Live = live ?? (_ => new()),
            Words = step => MonitorNotices.Words(step) ?? NoticeUpdates.Words(step),
            Icon = kind => kind switch
            {
                "spend" => ("\uE8C7", PDMark.Circle), // Payment card
                "balance" => ("\uEAFD", PDMark.Circle), // Money
                _ => NoticeUpdates.Icon(kind),
            },
        }, days);

    internal static PDGroup RetentionGroup(NoticeDaysSetting setting) => new(Title, setting);
}
