using System.Windows;
using PadinaDesign;
using static PadinaDesign.PD;
using static AgentsMonitor.App.BasicSettings;

namespace AgentsMonitor.App;

internal static class GeneralPage
{
    /// <summary>The app's promise beside the usage data switch.</summary>
    public const string Never = "Never account names, emails, topics, keys or how much you use.";

    public static UIElement Build(AppStore store, Shell shell)
    {
        var poll = new Live<int>(store, () => store.Settings.PollSeconds,
            seconds => new PDPicker<int>("Poll interval", [(30, "30s"), (60, "1m"), (180, "3m"), (300, "5m"), (600, "10m")],
                seconds, value => Save(store, store.Settings with { PollSeconds = value })));
        var startup = new StartWithWindowsToggle(shell);

        var badge = new Live<ProviderBadgeStyle>(store, () => store.Settings.ProviderBadge, style =>
            new PDPicker<ProviderBadgeStyle>("Provider badge",
                [(ProviderBadgeStyle.IconAndName, "Icon and name"), (ProviderBadgeStyle.Icon, "Icon only"),
                 (ProviderBadgeStyle.Name, "Name only"), (ProviderBadgeStyle.Hidden, "Hidden")], style,
                next => Save(store, store.Settings with { ProviderBadge = next })));
        var colours = new Live<(bool Coloured, bool Hidden)>(store,
            () => (store.Settings.ProviderColors, store.Settings.ProviderBadge == ProviderBadgeStyle.Hidden),
            value => new PDToggle("Color-code by provider", value.Coloured,
                on => Save(store, store.Settings with { ProviderColors = on })) { IsEnabled = !value.Hidden });
        var sample = new Live<(ProviderBadgeStyle Style, bool Coloured)>(store,
            () => (store.Settings.ProviderBadge, store.Settings.ProviderColors),
            value =>
            {
                var style = value.Style == ProviderBadgeStyle.Hidden ? ProviderBadgeStyle.IconAndName : value.Style;
                return new PDBlock(new PDFlow(8, Enum.GetValues<Provider>()
                    .Select(provider => AccountsPage.Badge(provider, style, value.Coloured)).ToArray()));
            });

        return new PDPane(
            new PDGroup("", poll, startup,
                new PDBlock(new PDButton("Agents Monitor Guide", () => shell.Kit.Guide.ShowTour(),
                    "A short tour of the tray, the panel, alerts and accounts", small: true) { HorizontalAlignment = HorizontalAlignment.Left })),
            WithCaption(new PDGroup("Accounts", badge, colours, sample),
                "Shown next to every account name here. In the panel, the provider's mark sits before each account's name unless the style is Hidden. Limit bars and the tray marks stay severity-colored — rename an account from the Accounts tab."),
            new PDGroup("Tray", new PDBlock(new PDButton("Tray and Panel Appearance…", () => shell.OpenSettings("Appearance"),
                "Settings › Appearance", small: true) { HorizontalAlignment = HorizontalAlignment.Left })),
            new PDGroup("",
                new Live<bool>(store, () => store.Settings.ToastEnabled, on =>
                    new PDToggle("Toast notifications", on, value => Save(store, store.Settings with { ToastEnabled = value }))),
                new Live<bool>(store, () => store.Settings.SoundEnabled, on =>
                    new PDToggle("Sound", on, value => Save(store, store.Settings with { SoundEnabled = value })))),
            new PDGroup("Command line",
                new Live<bool>(store, () => store.Settings.CommandsMayChangeProtected, on =>
                    new PDToggle("Let commands change protected settings", on,
                        value => Save(store, store.Settings with { CommandsMayChangeProtected = value }))),
                new PDBlock(V(4,
                    Caption("Allows commands to turn alerts on or off, change alert limits, spend rules and ntfy delivery, turn on usage data or automatic installs of updates, and remove accounts, rules and totals."),
                    Caption(!shell.Backend.Home.MadeUp && UserPath.Found()
                        ? "agents-monitor is available on your PATH."
                        : "agents-monitor was not found on your PATH.")))),
            NotificationHistory.RetentionGroup(shell.NoticeRetention()),
            PadinaKit.UpdateSettings.Group(shell.Kit.Updater),
            PadinaKit.UsageSettings.Group(shell.Kit.Usage, Never));
    }
}
