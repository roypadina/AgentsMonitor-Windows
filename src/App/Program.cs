using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AgentsMonitor.Platform;
using PadinaDesign;

namespace AgentsMonitor.App;

internal static class Program
{
    private const string Name = "Agents Monitor";
#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif

    /// <summary>0: ended or handed over to the running copy. 1: could not start. 2: the arguments make no sense.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (SignInPage.Address(args) is { } address)
        {
            SignInPage.Open(address);
            return 0;
        }
        StartOptions options;
        try { options = StartOptions.Read(args, DebugBuild); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Refuse(e.Message, 2); }

        var names = StartOptions.Names(options.Home);
        try
        {
            if (options.Order == "--quit") return TellQuit(options.Home, StartOptions.QuitNames(names));
            if (options.Order == "--cleanup") return Cleanup.Run(options.Home);
            using var only = TakeOrHandOver(options, names, out var forwarded);
            return only is null ? 0 : Run(options, names, forwarded);
        }
        catch (TimeoutException e)
        {
            return StartFailed(options, e, "Agents Monitor is already running, maybe in another Windows session of yours.");
        }
        catch (Exception e) when (options.Outcome is not null || e is IOException or UnauthorizedAccessException)
        {
            return StartFailed(options, e, $"Agents Monitor can't start. What went wrong is in {options.Home.File("log")}.");
        }
    }

    internal static int TellQuit(AppHome home, ShellKeys names)
    {
        var patience = Stopwatch.StartNew();
        do
        {
            if (!File.Exists(home.File("running.lock"))) return 0;
            using var only = InstanceLock.TryTake(home);
            if (only is not null || SecondStart.Tell(TimeSpan.Zero, names)) return 0;
            Thread.Sleep(100);
        } while (patience.Elapsed < TimeSpan.FromSeconds(10));
        return 1;
    }

    internal static InstanceLock? TakeOrHandOver(StartOptions options, ShellKeys names, out bool forwarded)
    {
        forwarded = false;
        var only = InstanceLock.TryTake(options.Home);
        if (only is not null) return only;

        var updating = options.Order == "--install-update" || options.Outcome is not null;
        if (!updating && options.AtSignIn) return null;
        var pending = updating ? new UpdateStart(options.Outcome, options.AtSignIn, options.Order == "--install-update").Leave(options.Home) : null;
        forwarded = pending is not null;
        if (updating) names = StartOptions.UpdateNames(names);

        // The running copy may be just starting, or taking a minute to finish saving a login.
        var patience = Stopwatch.StartNew();
        var queued = false;
        while (patience.Elapsed < TimeSpan.FromSeconds(70))
        {
            if (pending is not null && !File.Exists(pending)) return null;
            var heard = SecondStart.Tell(TimeSpan.Zero, names);
            if (heard && options.Order != "--install-update") return null;
            queued |= heard;
            Thread.Sleep(100);
            if (pending is not null && !File.Exists(pending)) return null;
            only = InstanceLock.TryTake(options.Home);
            if (only is not null) return only;
        }
        // A load can take longer. The copy will still read the request when its store is ready.
        if (queued || options.Outcome is not null) return null;
        if (pending is not null) File.Delete(pending);
        throw new TimeoutException();
    }

    private static int StartFailed(StartOptions options, Exception error, string words)
    {
        new Log(options.Home).Error("start", error);
        if (options.Outcome is null) return Refuse(words, 1);
        return 1;
    }

    private static int Run(StartOptions options, ShellKeys names, bool forwarded)
    {
        var log = new Log(options.Home);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception error) log.Error("end", error); };
        TaskScheduler.UnobservedTaskException += (_, e) => log.Error("task", e.Exception);

        Shell? shell = null;
        var reading = false;
        var readAgain = false;
        var reopen = false;
        var quitRequested = false;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var again = new SecondStart(() =>
        {
            if (shell is null) reopen = true;
            else shell.UserOpenedApp();
        }, names);
        using var quit = new SecondStart(() =>
        {
            if (shell is null) quitRequested = true;
            else shell.Quit();
        }, StartOptions.QuitNames(names));
        using var update = new SecondStart(ReadUpdateStarts, StartOptions.UpdateNames(names));
        // Guide and update windows are made inside the kit. Its cards use a nonactivating popup.
        EventManager.RegisterClassHandler(typeof(PDWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((_, _) => { if (shell is { IsEnding: false }) shell.Kit.MakeWay(); }));

        // One broken part must not end the alerts: the click is lost, the app goes on.
        app.DispatcherUnhandledException += (_, e) =>
        {
            log.Error("window", e.Exception);
            e.Handled = true;
        };
        app.SessionEnding += (_, _) => shell?.EndNow();
        // Not before Run: only then the thread has the context the store and every await need.
        app.Startup += async (_, _) =>
        {
            try
            {
                if (quitRequested)
                {
                    app.Shutdown();
                    return;
                }
                PDLook.Start(app, Name, icon: AppIcon.Picture());
                var questions = new Questions(() => shell?.IsEnding == true);
                shell = new(new Backend(options.Home, options.Endpoints, new DpapiSecretStore(options.Home), questions, TimeProvider.System, log), log);
                shell.Ending += again.Dispose;
                shell.Ending += update.Dispose;
                if (reopen) shell.UserOpenedApp();
                await shell.Begin(options.AtSignIn, forwarded ? null : options.Outcome);
                ReadUpdateStarts();
                if (!forwarded && options.Order == "--install-update") shell.InstallUpdate();
            }
            catch (Exception e)
            {
                // Setup is watching an update start and needs the exit code before it accepts the new version.
                log.Error("start", e);
                if (options.Outcome is null)
                {
                    shell?.EndNow();
                    Refuse($"Agents Monitor can't start. What went wrong is in {options.Home.File("log")}.", 1);
                }
                app.Shutdown(1);
            }
        };
        return app.Run();

        async void ReadUpdateStarts()
        {
            if (shell is not { IsReady: true }) return;
            if (reading)
            {
                readAgain = true;
                return;
            }
            reading = true;
            try
            {
                do
                {
                    readAgain = false;
                    foreach (var file in await Task.Run(() => UpdateStart.Pending(options.Home, shell.Clock.GetUtcNow())))
                    {
                        if (!shell.IsReady) return;
                        try
                        {
                            var request = await Task.Run(() => UpdateStart.Read(file, shell.Clock.GetUtcNow()));
                            if (!shell.IsReady) return;
                            if (request is null) continue;
                            if (request.Outcome is { } outcome) await shell.Kit.Updater.ApplyOutcome(outcome);
                            if (!shell.IsReady) return;
                            File.Delete(file);
                            if (request.Install) shell.InstallUpdate();
                            else if (!request.Silent && request.Outcome is { Failed: false }) shell.UserOpenedApp();
                        }
                        catch (FileNotFoundException) { }  // the start gave up waiting
                        catch (Exception e) { log.Error("update start", e); }
                    }
                } while (readAgain && shell.IsReady);
            }
            catch (Exception e) { log.Error("update start", e); }
            finally { reading = false; }
        }
    }

    private static int Refuse(string words, int code)
    {
        MessageBox.Show(words, Name, MessageBoxButton.OK, MessageBoxImage.Error);
        return code;
    }
}
