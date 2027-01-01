using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AgentsMonitor.Platform;
using PadinaDesign;

namespace AgentsMonitor.App;

/// <summary>
/// The app around its screens: tray, panel, Settings, pop-ups, and what `AppDelegate` starts. All on the window's thread. Making one shows
/// nothing and starts nothing (tests and pictures stop there); <see cref="Begin"/> does.
/// </summary>
internal sealed class Shell : IAlertChannels
{
    /// <summary>`didShowPanel` is from before the Welcome window: whoever has it ran the app before.</summary>
    private const string WelcomeKey = "didShowWelcome", OldShownKey = "didShowPanel";

    private readonly ShellKeys names;
    private readonly Log log;
    private StatusTray? tray;
    private PDPanelWindow? panel;
    private SettingsWindow? settings;
    private NotificationCentre? notifications;
    private Quiet? quiet;
    private CommandServer? commands;
    private Action? whenReady;
    private bool ready;
    private Task? ending;
    private readonly List<Task> unfinished = [];
    private DispatcherTimer? noticeTrim;
    private NotificationHistory? historyView;

    public Shell(Backend backend, Log log, bool preview = false)
    {
        (Backend, this.log) = (backend, log);
        names = StartOptions.Names(backend.Home);
        Alerts = new(() => Store.Settings, this, backend.Ntfy, e => log.Error("alert", e));
        StartWithWindows = new(keys: StartOptions.SignInNames(backend.Home, names));
        Popups = new(Store, this);
        var dispatcher = Dispatcher.CurrentDispatcher;
        Notices = new(preview ? null : Path.Combine(backend.Home.Data, MonitorNotices.FileName), Clock,
            action => dispatcher.BeginInvoke(action), Store);
        Kit = new(this, preview);
    }

    /// <summary>The parts behind the store: sign-ins, secrets, folders.</summary>
    public Backend Backend { get; }
    public AppStore Store => Backend.Store;
    /// <summary>The time for every countdown on the screen.</summary>
    public TimeProvider Clock => Backend.Clock;
    public Popups Popups { get; }
    internal MonitorNotices Notices { get; }
    /// <summary>Updates, guide, reports, cards and usage data.</summary>
    public KitParts Kit { get; }
    /// <summary>The panel or a window of ours is on the screen: nothing opens by itself now.</summary>
    public bool ShowsWindow => panel is not null || Application.Current?.Windows.OfType<PDWindow>().Any(w => w.IsVisible) == true;
    /// <summary>Sends an alert to the channels its account has on (Send Test Alert too).</summary>
    public AlertDelivery Alerts { get; }
    public StartWithWindows StartWithWindows { get; }
    public NotificationCentre Notifications => notifications ??= new(names);
    public Quiet Quiet => quiet ??= new();
    public bool IsEnding => ending is not null;
    public bool IsReady => ready && !IsEnding;

    // Start and end

    /// <param name="silent">Windows started the app at sign-in, or an update did in the background: nothing opens.</param>
    /// <param name="outcome">What the setup says about an update.</param>
    public async Task Begin(bool silent, PadinaKit.UpdateOutcome? outcome)
    {
        tray = new(Store, this, TogglePanel);
        if (silent) _ = ShowIconAgain();
        Store.OnAlerts = (alerts, account) =>
        {
            var allowed = alerts.Where(Store.Settings.Allows).ToSeq();
            if (allowed.Count == 0) return;
            StartNoticeHistory();
            var privacy = NoticePrivacy.Capture(Store);
            Kit.Alerted(Alerts.Deliver(allowed, account, out var desktop, out var phone,
                alert => Notices.Watch(alert, privacy)), desktop, phone);
        };
        Notifications.Clicked += OpenPanel;
        Store.OnChecked = Kit.Checked;
        Store.AccountChecked += Notices.AccountChecked;
        Store.OnFault = e => log.Error("store", e);
        Store.OnBlocked = () => MessageBox.Show($"Agents Monitor can't read its saved accounts yet. Another program may be using the files, or the disk is full:\n\n{Backend.Home.Data}\n\nIt goes on trying.",
            names.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        Quiet.Interrupted += Kit.MakeWay;
        Attempt("notifications", () => Notifications.Register(AppIcon.File));
        Attempt("start with Windows", StartWithWindows.FollowMove);
        _ = Watch("leftovers", Backend.SweepLeftovers());

        var commandHost = Backend.Home.MadeUp
            ? Store.Commands(Kit.App.Version, Backend.Profiles)
            : Store.Commands(Kit.App.Version, Backend.Profiles, ReadCommandSwitch, WriteCommandSwitch);
        Store.CommandState = commandHost.Snapshot;
        await Store.Start();
        if (IsEnding) return;
        StartNoticeHistory();
        var dispatcher = Dispatcher.CurrentDispatcher;
        Attempt("command channel", () => commands = new(Backend.Home, call => dispatcher.InvokeAsync(() => RunCommand(commandHost, call)).Task.Unwrap()));
#if !DEBUG
        if (!Backend.Home.MadeUp) Attempt("command PATH", () => UserPath.Register(Backend.Home));
#endif
        // A start at sign-in must not use up the Welcome window.
        var ranBefore = Json.Bool(Kept(WelcomeKey)) == true || Json.Bool(Kept(OldShownKey)) == true;
        await Kit.Begin(outcome, ranBefore, silent);
        if (IsEnding) return;
        ready = true;
        // Posted: a window that can't be drawn ends in the log, not this start and every later one.
        if (!silent) _ = Dispatcher.CurrentDispatcher.BeginInvoke(() => ShowWelcome());
        if (whenReady is { } wanted) _ = Dispatcher.CurrentDispatcher.BeginInvoke(() => WhenReady(wanted));
        whenReady = null;
    }

    internal int NoticeDays => MonitorNotices.Days(Kept(MonitorNotices.DaysKey));

    internal void OpenNotificationHistory()
    {
        if (Ready(OpenNotificationHistory)) (historyView ??= new(this)).Open();
    }

    internal PadinaKit.NoticeDaysSetting NoticeRetention() =>
        new(NoticeDays, (days, now) => Task.FromResult(Notices.History.Count(days, now)), ApplyNoticeDays);

    private async Task<string?> ApplyNoticeDays(int days, DateTimeOffset now)
    {
        try { Notices.History.Trim(days, now); }
        catch (PadinaKit.NoticeHistoryException e) { return $"Could not trim the notification history. {e.Message}"; }
        return await Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            var before = Kept(MonitorNotices.DaysKey);
            if (!SetKept(MonitorNotices.DaysKey, days)) return null;
            try { await Store.Save(); }
            catch (Exception)
            {
                SetKept(MonitorNotices.DaysKey, before?.DeepClone());
                return "Could not save how long notification history is kept.";
            }
            historyView?.DaysChanged();
            return null;
        }).Task.Unwrap();
    }

    private void StartNoticeHistory()
    {
        if (noticeTrim is not null) return;
        Notices.Start(NoticeDays);
        noticeTrim = new(DispatcherPriority.Background) { Interval = TimeSpan.FromDays(1) };
        noticeTrim.Tick += (_, _) => Notices.Trim(NoticeDays);
        noticeTrim.Start();
    }

    private async Task<CommandAnswer> RunCommand(AppStore.StoreCommandHost host, CommandCall call)
    {
        var answer = await host.Run(call);
        log.Say(FormattableString.Invariant($"command {CommandEngine.LogVerb(call)} {answer.Exit}"));
        return answer;
    }

    private bool? ReadCommandSwitch(string key) => key switch
    {
        "app.openAtLogin" => StartsWithWindows,
        "app.usageData" when Kit.Usage.HasEndpoint => Kit.Usage.Enabled,
        "app.updateChecks" when Kit.App.CanUpdate => Kit.Updater.CheckAutomatically,
        "app.updateInstall" when Kit.App.CanUpdate => Kit.Updater.InstallAutomatically,
        _ => null
    };

    private void WriteCommandSwitch(string key, bool on)
    {
        switch (key)
        {
            case "app.openAtLogin":
                if (on) StartWithWindows.TurnOn(); else StartWithWindows.TurnOff();
                if (StartsWithWindows != on) throw new InvalidOperationException("Windows refused the startup change.");
                break;
            case "app.usageData": Kit.Usage.Enabled = on; break;
            case "app.updateChecks": Kit.Updater.CheckAutomatically = on; break;
            case "app.updateInstall": Kit.Updater.InstallAutomatically = on; break;
        }
    }

    public void UserOpenedApp() => WhenReady(() =>
    {
        Kit.Guide.UserOpenedApp();
        if (!ShowWelcome()) OpenSettings();
    });

    private bool ShowWelcome()
    {
        if (!IsReady || Json.Bool(Kept(WelcomeKey)) == true) return false;
        WelcomeWindow.Show(this);
        if (!IsEnding) Keep(WelcomeKey, true);
        return true;
    }

    public void InstallUpdate() => WhenReady(Kit.InstallUpdate);

    /// <summary>The icon and the windows go at once; the program ends when everything is saved.</summary>
    public async void Quit()
    {
        await End();
        Application.Current?.Shutdown();
    }

    /// <summary>Windows is signing out or shutting down and gives a few seconds: the files are saved before this returns.</summary>
    public void EndNow()
    {
        var saved = new DispatcherFrame();
        var patience = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Normal, (_, _) => saved.Continue = false, Dispatcher.CurrentDispatcher);
        async void Wait()
        {
            await End();
            saved.Continue = false;
        }
        Wait();
        if (saved.Continue) Dispatcher.PushFrame(saved);
        patience.Stop();
    }

    private async Task ShowIconAgain()
    {
        await Task.Delay(TimeSpan.FromSeconds(30));
        tray?.ShowAgain();
    }

    /// <summary>The app does not end before this has: something typed is still being saved.</summary>
    public void WaitFor(Task work) => unfinished.Add(work);

    /// <summary>The app is ending. A start from now on must become a copy of its own.</summary>
    public event Action? Ending;

    private Task End()
    {
        if (ending is not null) return ending;
        var joined = commands?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        ending = Dispatcher.CurrentDispatcher.InvokeAsync(() => Finish(joined), DispatcherPriority.Send).Task.Unwrap();
        Ending?.Invoke();
        return ending;
    }

    private async Task Finish(Task joined)
    {
        await Watch("command channel", joined);
        Backend.EndSignIns();
        ClosePanel();
        noticeTrim?.Stop();
        Popups.CloseAll();
        Kit.Dispose();
        settings?.Close();
        // Also a sheet that was opened from the panel. What the quit itself has to say comes after this.
        foreach (var open in Application.Current?.Windows.OfType<PDWindow>().Where(w => w.IsVisible).ToArray() ?? []) open.Close();
        tray?.Dispose();
        tray = null;
        quiet?.Dispose();
        await Watch("save", Task.WhenAny(Task.WhenAll(unfinished), Task.Delay(TimeSpan.FromSeconds(3))));
        await Watch("quit", Backend.Stop());
        notifications?.Dispose();
        Backend.Dispose();
        // A send that already finished may still have its result posted to this dispatcher.
        await Dispatcher.Yield(DispatcherPriority.Normal);
        await Notices.Flush(TimeSpan.FromMilliseconds(250), PopupEnd.Quit);
    }

    // What the screens call

    /// <param name="page">A page's title ("OpenRouter"); null: the one that was open last.</param>
    public void OpenSettings(string? page = null)
    {
        if (!Ready(() => OpenSettings(page))) return;
        ClosePanel();
        Kit.MakeWay();
        if (settings is null)
        {
            Kit.Usage.Count(PadinaKit.UsageCounter.SettingsOpened);
            settings = new(Store, this);
            settings.Closed += (_, _) => settings = null;
        }
        if (page is not null) settings.Go(page);
        settings.Bring();
    }

    public void ClosePanel() => panel?.Close();

    /// <summary>In the user's browser. https only: some addresses come from a server.</summary>
    public void OpenAddress(Uri address)
    {
        if (IsEnding || address is not { IsAbsoluteUri: true, Scheme: "https" }) return;
        Attempt("browser", () => Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose());
    }

    public void SignInAgain(Guid accountId)
    {
        if (!Ready(() => SignInAgain(accountId))) return;
        ClosePanel();
        SignInAgainSheet.Show(Store, this, accountId);
    }

    public void ReportBug() => Report(PadinaKit.FeedbackKind.Bug);
    public void RequestFeature() => Report(PadinaKit.FeedbackKind.Feature);

    private void Report(PadinaKit.FeedbackKind kind)
    {
        if (!Ready(() => Report(kind))) return;
        ClosePanel();
        Kit.MakeWay();
        Kit.Cards.Report.Show(kind);
    }

    public void Support()
    {
        if (!Ready(Support)) return;
        ClosePanel();
        Kit.MakeWay();
        Kit.Cards.OpenTip();
    }

    public bool StartsWithWindows
    {
        get
        {
            try { return StartWithWindows.State == SignInStart.On; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    public void About() => OpenSettings("About");

    public async void Refresh()
    {
        Kit.Usage.Count("refreshes");
        await Store.Refresh();
        await Store.RefreshAnthropicSpendNow();
    }

    /// <summary>What a screen remembers between starts, in `state.json` under `app`.</summary>
    public JsonNode? Kept(string key) => Json.At(JsonNode.Parse(Store.App.GetRawText()), key);

    public void Keep(string key, JsonNode? value)
    {
        if (SetKept(key, value)) _ = Watch("save", Store.Save());
    }

    private bool SetKept(string key, JsonNode? value)
    {
        if (JsonNode.DeepEquals(Kept(key), value)) return false;
        var all = JsonNode.Parse(Store.App.GetRawText())!.AsObject();
        all[key] = value;
        Store.App = JsonSerializer.SerializeToElement(all);
        return true;
    }

    /// <summary>Shared shortcuts and the panel's notification history shortcut.</summary>
    public void Shortcuts(Window window) => window.PreviewKeyDown += (_, e) =>
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Action? run = e.Key switch
        {
            Key.R => Refresh,
            Key.OemComma => () => OpenSettings(),
            Key.Q => Quit,
            Key.H when window is PDPanelWindow => OpenNotificationHistory,
            _ => null,
        };
        if (run is null) return;
        e.Handled = true;
        run();
    };

    // Alerts

    void IAlertChannels.PopUp(Alert alert, bool sound, Action<bool> completed) => Popups.PopUp(alert, sound, completed);
    void IAlertChannels.Notify(Alert alert, bool banner) => Notifications.Show(alert, banner);
    void IAlertChannels.PopUp(Alert alert, bool sound, Action<bool> completed, IAlertDeliveryNotice? notice) =>
        Popups.PopUp(alert, sound, completed, notice as MonitorNotices.AlertNotice);
    bool IAlertChannels.Notify(Alert alert, bool banner, IAlertDeliveryNotice? notice) =>
        Notifications.Show(alert, banner, notice?.Id);

    // Panel

    private void TogglePanel()
    {
        if (panel is not null) ClosePanel();
        else OpenPanel();
    }

    private void OpenPanel()
    {
        if (Ready(OpenPanel)) ShowPanel();
    }

    private void ShowPanel()
    {
        ClosePanel();
        Kit.MakeWay();
        Kit.Usage.Count("popoverOpened");
        var opened = System.Diagnostics.Stopwatch.StartNew();
        // The cards take 700 at most, as on the Mac, and scroll; the rest is the header's.
        var window = panel = new PDPanelWindow(Store.Settings.Look.PopoverWidth, 860) { Fits = true, Content = new PanelView(Store, this, new PanelState()) };
        Shortcuts(window);
        window.Closed += (_, _) =>
        {
            tray?.PanelClosed();
            if (panel == window) panel = null;
            Kit.PanelClosed(opened.Elapsed);
        };
        window.ShowAtTray();
    }

    // Before the saved state is there a screen would show, and keep, an empty one: the last wish waits.
    public void WhenReady(Action wish)
    {
        if (Ready(wish)) wish();
    }

    private bool Ready(Action wish)
    {
        if (!ready && !IsEnding) whenReady = wish;
        return IsReady;
    }

    private void Attempt(string part, Action action)
    {
        try { action(); }
        // Registry, shell or browser said no: that part is missing, the app goes on.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception) { log.Error(part, e); }
    }

    private async Task Watch(string part, Task task)
    {
        try { await task; }
        catch (Exception e) { log.Error(part, e); }
    }
}
