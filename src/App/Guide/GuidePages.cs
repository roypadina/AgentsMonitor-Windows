using System.Windows;
using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>The tour pages from GuideContent.swift, in the same order.</summary>
internal static class GuidePages
{
    public static readonly IReadOnlyList<GuidePage> Tour =
    [
        Page("menu-bar", "Agents Monitor lives in the tray",
            "The tray icon shows one coloured mark per account: green with room, orange from the tray’s warning level, red at the limit. By default the number, if shown, is for the account with most room. Click for the panel, where Ctrl+R refreshes.",
            "The tray icon with a number above three coloured marks, and the panel open beside it.", GuideSamples.TrayAndPanel),
        Page("popover", "Every limit at a glance",
            "Each account is a card with small bars for its 5h, 7d and per-model limits and the reset time under each: orange from the warning level, red at the limit. An account that needs you shows why in place of its bars.",
            "Three account cards with 5h, 7d and per-model bars and reset times, one bar orange.", GuideSamples.Cards),
        Page("graphs", "Details in the card",
            "Click an account’s card to open it in place: each limit with its reset date and pace, History over a day, week or month, and extra usage per day or month when available. Every card closes again when the panel closes.",
            "An open account card with three History graphs and Day, Week and Month choices.", GuideSamples.Graphs),
        Page("alerts", "Warned before a limit runs out",
            "At 80% and again at 95%, you get a notification and a toast with sound, or an ntfy push to your phone. Change both levels in Settings › Alerts, and pick Windows alerts or ntfy alerts per account. Several toasts at once arrive as one group.",
            "A group of two alerts: a critical one open, a warning below it.", GuideSamples.Alerts),
        Page("alert-style", "Choose how alerts look",
            "Settings › Alert Style picks how warnings and critical alerts look. Point at an alert to keep it open, drag it to move it, or choose Snooze to see it later if the limit still applies. Copy for Agent is beside Snooze.",
            "A warning Meter and a critical Meter beside Settings › Alert Style.", GuideSamples.AlertStyles) with
            { Updated = "1.28.0", Changed = "Drag alerts to move them, or choose Snooze." },
        Page("notification-history", "See what happened to alerts",
            "Open Notification History (Ctrl+H) from the panel’s More menu or by right-clicking the tray icon. Expand a row for its timeline. In Settings › General you can choose how long to keep it.",
            "Notification History with missed, snoozed, handled and phone alerts.", GuideSamples.NotificationHistory) with
            { Introduced = "1.28.0" },
        Page("accounts", "Your accounts are found for you",
            "Claude Code and Codex logins on this PC are added by themselves. In Settings › Accounts, + › “Claude Account…” lists your other Claude Code profiles. Rename an account, or choose where it shows with Show in.",
            "The accounts list in Settings with one account selected and its Show in setting.", GuideSamples.Accounts),
        Page("account-file", "Take your account list with you",
            "In Settings › Accounts, choose “Export…” and copy the file to the other computer. There, choose Import from File…, review the changes and sign in as needed. Agents Monitor and AgentsSessionHopper use separate files.",
            "An import preview showing a new Claude account and an account that stays.", GuideSamples.AccountFilePreview),
        Page("api-spend", "Watch API spend too",
            "Settings › OpenRouter tracks your OpenRouter keys and balance, with spend alerts; Settings › Anthropic API your Console keys. Click a section or a key to open it. Settings › API Keys picks which keys show, also for new ones.",
            "OpenRouter balance and key spend, with the Anthropic API section collapsed to its total.", GuideSamples.ApiSpend),
        Page("menu", "Right-click for the rest",
            "Right-click the tray icon for Notification History, updates, Settings and this guide. Choose when to hear about updates in Settings › General.",
            "The tray icon’s right-click menu.", GuideSamples.Menu)
    ];

    public static readonly IReadOnlyList<GuidePage> News =
    [
        new()
        {
            Id = "update-notices", Introduced = "1.28.0", Title = "Updates and alerts on your terms",
            Text = "Choose when to hear about new versions in Settings › General. Drag alerts to move them or choose Snooze to see them later if they still apply.",
            Picture = "The Updates settings with Once a week selected and an update ready.",
            Art = GuideSamples.UpdateNotices, ShowInGuide = "alert-style",
        },
        new()
        {
            Id = "copy-for-agent", Introduced = "1.28.0", Title = "Copy for Agent",
            Text = "Click Copy for Agent, then paste into an agent session you already have open. The prompt holds the alert and how the agent can read more, and copying changes nothing. In a group, open the row first.",
            Picture = "A warning Meter with the Copy for Agent button.",
            Art = GuideSamples.CopyForAgent, ShowInGuide = "alert-style",
        },
        new()
        {
            Id = "notification-history", Introduced = "1.28.0", Title = "Notification History",
            Text = "See what you missed, what you snoozed and which alerts were sent to your phone. Open Notification History with Ctrl+H. It starts with this update and stays on this PC.",
            Picture = "Notification History with missed, snoozed, handled and phone alerts.",
            Art = GuideSamples.NotificationHistory, ShowInGuide = "notification-history",
        }
    ];

    private static GuidePage Page(string id, string title, string text, string picture, Func<FrameworkElement> art) =>
        new() { Id = id, Introduced = "1.0", Title = title, Text = text, Picture = picture, Art = art };
}
