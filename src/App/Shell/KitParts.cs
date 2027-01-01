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
    public static readonly Uri ChangelogAddress = new(Repository + "/blob/main/CHANGELOG.md");
    public const string SupporterNote = "Tipped on Ko-fi? Add your Ko-fi name and your request goes to the front of my queue.";
    // The version alone tells two releases apart; the relay wants a number beside it.
    private const int Build = 1;
    private const string AlertsSentKey = "alertsSent", LastAlertKey = "lastAlertAt", ChecksKey = "usageChecks", InstalledKey = "installedAt";

    private readonly Shell shell;
    private readonly KitStore store;
    private readonly UpdateWindow updateWindow;
    private readonly DispatcherTimer quarter = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly DispatcherTimer calm = new() { Interval = TimeSpan.FromSeconds(10) };
    private IDisposable? updateHistory;
    private bool begun;
    private DateTimeOffset? plannedCard;

    public KitParts(Shell shell, bool preview, KitApp? fixtureApp = null)
    {
        this.shell = shell;
        App = fixtureApp ?? KitApp.From(typeof(KitParts).Assembly, "Agents Monitor", Slug, Repository, shell.Backend.Home.Data);
        store = preview ? new KitStore(null) : KitStore.For(App);
        if (!preview) FileWindow.Start(store);
        var window = Dispatcher.CurrentDispatcher;
        Updater = new(App, store, new(() => shell.Backend.BusyWith ?? Cards?.Report.BusyWith, shell.Backend.Settle, shell.Quit,
            action => window.BeginInvoke(action), Unused));
        updateWindow = new(Updater);
        Usage = new(App, store, Build, () => Updater.ForUsageData, KitApps.UninstallKeys,
            appSettings: () => AgentsMonitor.UsageFacts.Settings(shell.Store, shell.StartsWithWindows));
        Guide = new(App, store, new(GuidePages.Tour, GuidePages.News, () => WelcomeWindow.IsShowing || shell.ShowsWindow,
            ChangelogAddress, ReadChangelog()));
        Guide.OpenedByUser += news => Usage.Count(news ? UsageCounter.WhatsNewOpened : UsageCounter.GuideOpened);
        Cards = new(App, store, Usage, new("https://ko-fi.com/roypadina"), Build, () => AgentsMonitor.UsageFacts.Diagnostics(shell.Store),
            supporterNote: SupporterNote);
        if (!preview) Cards.Report.KeepDraft();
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
    public async Task Begin(UpdateOutcome? outcome, bool ranBefore, bool silent)
    {
        Usage.AwaitingWelcome = !ranBefore;
        begun = true;
        if (store.Date(InstalledKey) is null) store.Set(InstalledKey, shell.Clock.GetUtcNow());
        // The setup's news first: a version that failed must not install itself again.
        if (outcome is not null) await Updater.ApplyOutcome(outcome);
        if (shell.IsEnding) return;
        updateHistory = NoticeUpdates.Record(shell.Notices.History, Updater);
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
        if (!shell.IsEnding) await Updater.Install();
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
        plannedCard = null;
        Cards.Close();
    }

    /// <summary>The panel was looked at and closed: ten seconds later may be the moment for a card, as on the Mac.</summary>
    public void PanelClosed(TimeSpan open)
    {
        calm.Stop();
        plannedCard = null;
        if (!shell.IsReady || shell.Quiet.Locked || open < TimeSpan.FromSeconds(2) || !shell.Store.IsCalm) return;
        plannedCard = shell.Clock.GetUtcNow();
        calm.Start();
    }

    private void TryCard()
    {
        calm.Stop();
        var now = shell.Clock.GetUtcNow();
        var age = now - plannedCard ?? TimeSpan.MaxValue;
        plannedCard = null;
        if (!shell.IsReady || shell.Quiet.Locked || age < TimeSpan.Zero || age >= TimeSpan.FromSeconds(30)) return;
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

    internal static string ReadChangelog()
    {
        using var reader = new StreamReader(typeof(KitParts).Assembly.GetManifestResourceStream("AgentsMonitor.Changelog.md")!);
        return reader.ReadToEnd();
    }

    private static TimeSpan Unused() => DesktopQuiet.Read().IdleSeconds is var seconds && double.IsFinite(seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    public void Dispose()
    {
        quarter.Stop();
        calm.Stop();
        if (begun) Cards.Close();
        Guide.Dispose();
        updateWindow.Dispose();
        updateHistory?.Dispose();
        Updater.Dispose();
        Usage.Stop();
    }
}
