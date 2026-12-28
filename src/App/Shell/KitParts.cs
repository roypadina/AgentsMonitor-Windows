using System.IO;
using System.Windows;
using System.Windows.Threading;
using AgentsMonitor.Platform;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>Updates, guide, reports, cards and usage data: the shared kit's parts, joined to this app. One per <see cref="Shell"/>, on the window's thread.</summary>
internal sealed class KitParts : IDisposable
{
    public const string Slug = "agentsmonitor-windows", Repository = "https://github.com/roypadina/AgentsMonitor-Windows";
    // The version alone tells two releases apart; the relay wants a number beside it.
    private const int Build = 1;
    private const string AlertsSentKey = "alertsSent", LastAlertKey = "lastAlertAt", ChecksKey = "usageChecks", InstalledKey = "installedAt";

    private readonly Shell shell;
    private readonly KitStore store;
    private readonly UpdateWindow updateWindow;
    private readonly DispatcherTimer quarter = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly DispatcherTimer calm = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool begun;

    public KitParts(Shell shell)
    {
        this.shell = shell;
        App = KitApp.From(typeof(KitParts).Assembly, "Agents Monitor", Slug, Repository, shell.Backend.Home.Data);
        store = KitStore.For(App);
        var window = Dispatcher.CurrentDispatcher;
        Updater = new(App, store, new(() => shell.Backend.BusyWith, shell.Backend.Settle, shell.Quit,
            action => window.BeginInvoke(action), Unused));
        updateWindow = new(Updater);
        Usage = new(App, store, Build, () => Updater.ForUsageData, KitApps.UninstallKeys,
            appSettings: () => AgentsMonitor.UsageFacts.Settings(shell.Store, shell.StartsWithWindows));
        Guide = new(App, store, new(GuidePages.Tour, GuidePages.News, () => WelcomeWindow.IsShowing || shell.ShowsWindow));
        Guide.OpenedByUser += news => Usage.Count(news ? UsageCounter.WhatsNewOpened : UsageCounter.GuideOpened);
        Cards = new(App, store, Usage, new("https://ko-fi.com/roypadina"), Build, () => AgentsMonitor.UsageFacts.Diagnostics(shell.Store));
        quarter.Tick += (_, _) => SendUsage();
        calm.Tick += (_, _) => TryCard();
    }

    public KitApp App { get; }
    public Updater Updater { get; }
    public UsageData Usage { get; }
    public Guide Guide { get; }
    public ContactCards Cards { get; }

    /// <param name="ranBefore">This PC had the app before: What's New is for it, the tour is not.</param>
    /// <param name="silent">Windows or an update in the background started the app: nothing opens.</param>
    public void Begin(UpdateOutcome? outcome, bool ranBefore, bool silent)
    {
        begun = true;
        if (store.Date(InstalledKey) is null) store.Set(InstalledKey, shell.Clock.GetUtcNow());
        // The setup's news first: a version that failed must not install itself again.
        _ = Updater.ApplyOutcome(outcome);
        Updater.Start();
        Usage.Start(shell.Clock.GetUtcNow());
        Guide.Start(ranBefore, silent);
        SendUsage();
        quarter.Start();
    }

    /// <summary>For `--install-update`: CI proves a real update with it.</summary>
    public async void InstallUpdate()
    {
        await Updater.CheckNow();
        await Updater.Install();
    }

    /// <summary>One round of checks that brought numbers.</summary>
    public void Checked() => store.Set(ChecksKey, Checks + 1);

    private int Checks => (int)(store.Number(ChecksKey) ?? 0);

    /// <param name="sent">How many alerts reached at least one channel.</param>
    public void Alerted(int sent, int desktop = 0, int phone = 0)
    {
        if (sent <= 0) return;
        store.Set(LastAlertKey, shell.Clock.GetUtcNow());
        store.Set(AlertsSentKey, (store.Number(AlertsSentKey) ?? 0) + sent);
        Usage.Count("alerts", sent);
        Usage.Count("macAlerts", desktop);
        Usage.Count("phoneAlerts", phone);
        MakeWay();
    }

    /// <summary>A window of ours opens, or something needs the user: no card now.</summary>
    public void MakeWay()
    {
        calm.Stop();
        Cards.Close();
    }

    /// <summary>The panel was looked at and closed: ten seconds later may be the moment for a card, as on the Mac.</summary>
    public void PanelClosed(TimeSpan open)
    {
        calm.Stop();
        if (begun && open >= TimeSpan.FromSeconds(2) && shell.Store.IsCalm) calm.Start();
    }

    private void TryCard()
    {
        calm.Stop();
        var now = shell.Clock.GetUtcNow();
        var numbers = shell.Store;
        Cards.MaybeShow(new(now, store.Date(InstalledKey), App.Version, Checks, Checks,
            Calm: !numbers.IsRefreshing && numbers.IsCalm && !numbers.SpentExtraUsageToday(now) && DesktopQuiet.Read().Settled)
        {
            CardShowing = shell.ShowsWindow || Guide.IsShowing || Guide.QuietForSupport(now),
            LastAlert = store.Date(LastAlertKey),
            FeedbackMinUses = 200,
        }, () => UsageFacts.Receipt(numbers, Checks, (int)(store.Number(AlertsSentKey) ?? 0), store.Date(InstalledKey)), ProgramDate());
    }

    private void SendUsage() => _ = Usage.SendIfDueAsync(shell.Clock.GetUtcNow(), store.Date(InstalledKey));

    private static DateTimeOffset? ProgramDate() => Environment.ProcessPath is { } program ? File.GetLastWriteTimeUtc(program) : null;

    private static TimeSpan Unused() => DesktopQuiet.Read().IdleSeconds is var seconds && double.IsFinite(seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    public void Dispose()
    {
        quarter.Stop();
        calm.Stop();
        if (begun) Cards.Close();
        Guide.Dispose();
        updateWindow.Dispose();
        Updater.Dispose();
        Usage.Stop();
    }
}
