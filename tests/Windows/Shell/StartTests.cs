using System.IO;
using AgentsMonitor.App;
using AgentsMonitor.Platform;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class StartTests : IDisposable
{
    private readonly TestDirs dirs = new();
    public void Dispose() => dirs.Dispose();

    [Fact]
    public void ADebugBuildRefusesTheRealHome()
    {
        Assert.Throws<ArgumentException>(() => StartOptions.Read([], debugBuild: true));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--at-sign-in"], debugBuild: true));
        Assert.False(StartOptions.Read(["--real-home"], debugBuild: true).Home.MadeUp);
        Assert.False(StartOptions.Read([], debugBuild: false).Home.MadeUp);
    }

    [Fact]
    public void AnotherServerOnlyWithAMadeUpHome()
    {
        var home = dirs.New();
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--server", "http://127.0.0.1:8080/"], debugBuild: false));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--real-home", "--server", "http://127.0.0.1:8080/"], debugBuild: true));
        Assert.Throws<InvalidOperationException>(() => StartOptions.Read(["--home", home, "--server", "https://example.com/"], debugBuild: true));
        var options = StartOptions.Read(["--home", home, "--server", "http://127.0.0.1:8080/", "--at-sign-in"], debugBuild: true);
        Assert.True(options.Home.MadeUp && options.AtSignIn);
        Assert.Equal("127.0.0.1", options.Endpoints.ClaudeUsage.Host);
        Assert.Same(Endpoints.Real, StartOptions.Read(["--home", home], debugBuild: true).Endpoints);
    }

    [Fact]
    public void ArgumentsThatMakeNoSenseStopTheStart()
    {
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--hom", dirs.New()], debugBuild: false));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--home"], debugBuild: false));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--home", dirs.New(), "--real-home"], debugBuild: true));
        Assert.Throws<InvalidOperationException>(() => StartOptions.Read(["--home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)], debugBuild: true));
    }

    [Theory]
    [InlineData("--quit")]
    [InlineData("--cleanup")]
    [InlineData("--install-update")]
    public void SetupOrdersReachTheApp(string order)
    {
        var options = StartOptions.Read(["--home", dirs.New(), order], debugBuild: true);
        Assert.Equal(order, options.Order);
    }

    [Fact]
    public void BackgroundStartsLikeWindowsSignIn()
    {
        var options = StartOptions.Read(["--home", dirs.New(), "--background"], debugBuild: true);
        Assert.True(options.AtSignIn);
        Assert.Null(options.Order);
    }

    [Theory]
    [InlineData("--updated-from", false)]
    [InlineData("--update-failed", true)]
    public void SetupTellsTheAppTheUpdateOutcome(string argument, bool failed)
    {
        var home = dirs.New();
        var options = StartOptions.Read(["--home", home, "--background", argument, "1.2.3"], debugBuild: true);
        Assert.True(options.AtSignIn);
        Assert.Equal(new UpdateOutcome("1.2.3", failed), options.Outcome);
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--home", home, argument], debugBuild: true));
    }

    [Fact]
    public void ACopyOnAMadeUpHomeHasItsOwnNames()
    {
        var (one, two) = (StartOptions.Names(dirs.Home()), StartOptions.Names(dirs.Home()));
        Assert.Equal(3, new[] { ShellKeys.Real, one, two }.Select(k => k.SecondStart).Distinct().Count());
        Assert.NotEqual(ShellKeys.Real.AppId, one.AppId);
        Assert.NotEqual(ShellKeys.Real.ClickClass, one.ClickClass);
        Assert.Equal(ShellKeys.Real, StartOptions.Names(AppHome.Real()));
        Assert.Equal("AgentsMonitor-quit", StartOptions.QuitNames(ShellKeys.Real).SecondStart);
        foreach (var names in new[] { ShellKeys.Real, one, two })
        {
            var quit = StartOptions.QuitNames(names);
            var update = StartOptions.UpdateNames(names);
            Assert.Equal(3, new[] { names.SecondStart, quit.SecondStart, update.SecondStart }.Distinct().Count());
        }
    }

    [Fact]
    public void CleanupKeepsSettingsAndRemovesStartupAndLeftoverSignIn()
    {
        var home = dirs.Home();
        var signIn = home.File("sign-in");
        Directory.CreateDirectory(signIn);
        File.WriteAllText(Path.Combine(signIn, "unfinished.json"), "{}");
        File.WriteAllText(home.File("state.json"), "{}");

        var names = StartOptions.SignInNames(home, StartOptions.Names(home));
        var startup = new StartWithWindows(keys: names);
        try
        {
            startup.TurnOn();
            using var run = names.Root.OpenSubKey($@"{names.StartupFolder}\{ShellKeys.Run}")!;
            Assert.NotNull(run.GetValue(names.AppName));

            Sta.Run(() => Assert.Equal(0, Cleanup.Run(home)));

            Assert.Null(run.GetValue(names.AppName));
            Assert.Equal("{}", File.ReadAllText(home.File("state.json")));
            Assert.False(Directory.Exists(signIn));
        }
        finally { startup.TurnOff(); }
    }

    [Fact]
    public void CleanupLeavesTheRunningCopyAlone()
    {
        var home = dirs.Home();
        using var only = InstanceLock.TryTake(home);
        Assert.NotNull(only);
        Directory.CreateDirectory(home.File("sign-in"));
        var unfinished = home.File("sign-in", "unfinished.json");
        File.WriteAllText(unfinished, "{}");

        Assert.Equal(1, Cleanup.Run(home));
        Assert.Contains("still open", File.ReadAllText(home.File(Cleanup.Problem)));
        Assert.Equal("{}", File.ReadAllText(unfinished));
        Assert.False(Directory.Exists(home.File("log")));
    }

    [Fact]
    public void CleanupTellsTheSetupWhatIsLeft()
    {
        var home = dirs.Home();
        Directory.CreateDirectory(home.File("sign-in"));
        using (File.Open(home.File("sign-in", "held.json"), FileMode.Create, FileAccess.Write, FileShare.None))
            Sta.Run(() => Assert.Equal(1, Cleanup.Run(home)));
        Assert.Contains(home.File("sign-in"), Assert.Single(File.ReadAllLines(home.File(Cleanup.Problem))));

        Sta.Run(() => Assert.Equal(0, Cleanup.Run(home)));
        Assert.False(Directory.Exists(home.File("sign-in")));
    }

    [Fact]
    public void QuitWithoutACopyReturnsEvenBeforeTheDataFolderExists()
    {
        var home = dirs.Home();
        Assert.Equal(0, Program.TellQuit(home, StartOptions.QuitNames(StartOptions.Names(home))));
        Assert.False(Directory.Exists(home.Data));
    }

    [Fact]
    public void QuitWaitsForTheStartingCopysEvent() => Sta.Run(async () =>
    {
        var home = dirs.Home();
        using var only = InstanceLock.TryTake(home);
        Assert.NotNull(only);
        var names = StartOptions.QuitNames(StartOptions.Names(home));
        var quitting = Task.Run(() => Program.TellQuit(home, names));
        await Task.Delay(200);
        Assert.False(quitting.IsCompleted);
        var told = new TaskCompletionSource();
        using var quit = new SecondStart(told.SetResult, names);
        Assert.Equal(0, await quitting.WaitAsync(TimeSpan.FromSeconds(5)));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(5));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstallWaitsForAcceptanceOrTakesOverFromAnEndingCopy(bool ending) => Sta.Run(async () =>
    {
        var home = dirs.Home();
        var names = StartOptions.Names(home);
        using var only = InstanceLock.TryTake(home);
        Assert.NotNull(only);
        var told = new TaskCompletionSource();
        using var update = new SecondStart(() => told.TrySetResult(), StartOptions.UpdateNames(names));
        var options = new StartOptions(home, Endpoints.Real, false) { Order = "--install-update" };
        var starting = Task.Run(() => Program.TakeOrHandOver(options, names, out _));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(starting.IsCompleted);
        var now = TimeProvider.System.GetUtcNow();
        var file = Assert.Single(UpdateStart.Pending(home, now));
        Assert.True(UpdateStart.Read(file, now)!.Install);
        if (ending)
        {
            update.Dispose();
            only.Dispose();
            using var next = await starting.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(next);
            Assert.Equal(file, Assert.Single(UpdateStart.Pending(home, now)));
        }
        else
        {
            File.Delete(file);  // the running copy takes the request when its store is ready
            Assert.Null(await starting.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondStartLeavesItsOutcomeAndQuietFlag(bool silent) => Sta.Run(async () =>
    {
        var home = dirs.Home();
        var names = StartOptions.Names(home);
        using var only = InstanceLock.TryTake(home);
        Assert.NotNull(only);
        var told = new TaskCompletionSource();
        using var update = new SecondStart(() => told.TrySetResult(), StartOptions.UpdateNames(names));
        using var again = new SecondStart(() => Assert.Fail("Update outcomes use their own event"), names);
        var outcome = new UpdateOutcome("1.2.3", Failed: silent);
        var options = new StartOptions(home, Endpoints.Real, silent) { Outcome = outcome };
        Assert.Null(await Task.Run(() => Program.TakeOrHandOver(options, names, out _)).WaitAsync(TimeSpan.FromSeconds(5)));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var now = TimeProvider.System.GetUtcNow();
        Assert.Equal(new UpdateStart(outcome, silent, Install: false), UpdateStart.Read(Assert.Single(UpdateStart.Pending(home, now)), now));
    });

    [Fact]
    public void OldInstallStartsAndTemporaryFilesExpireButOutcomesStay()
    {
        var home = dirs.Home();
        Directory.CreateDirectory(home.Data);
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var install = new UpdateStart(null, Silent: false, Install: true);
        var rollback = new UpdateStart(new UpdateOutcome("1.2.3", Failed: true), Silent: true, Install: false);
        var old = install.Leave(home);
        var recent = install.Leave(home);
        var outcome = rollback.Leave(home);
        var both = (rollback with { Install = true }).Leave(home);
        var legacy = home.File("update-start-example.json");
        File.Copy(old, legacy);
        File.WriteAllText(old, "unreadable");
        var oldTemp = home.File("update-start-old.json.tmp");
        var recentTemp = home.File("update-start-recent.json.tmp");
        File.WriteAllText(oldTemp, "");
        File.WriteAllText(recentTemp, "");
        foreach (var file in new[] { old, legacy, outcome, both, oldTemp })
            File.SetLastWriteTimeUtc(file, now.UtcDateTime.AddMinutes(-11));
        foreach (var file in new[] { recent, recentTemp })
            File.SetLastWriteTimeUtc(file, now.UtcDateTime.AddMinutes(-9));

        Assert.Equal(5, UpdateStart.Pending(home, now).Length);
        Assert.False(File.Exists(oldTemp));
        Assert.True(File.Exists(recentTemp));
        Assert.Null(UpdateStart.Read(old, now));
        Assert.Null(UpdateStart.Read(legacy, now));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(legacy));
        Assert.Equal(install, UpdateStart.Read(recent, now));
        Assert.Equal(rollback, UpdateStart.Read(outcome, now));
        Assert.Equal(rollback, UpdateStart.Read(both, now));
        Assert.True(File.Exists(outcome));
    }

    [Fact]
    public async Task QuestionsAnswerAsCancelWhileEnding()
    {
        var questions = new Questions(() => true);
        Assert.Null(await questions.Choose("Choose a name", "Choose an account", ["Example"]));
        Assert.False(await questions.Ask("Remove this account?", "Remove the account from the panel.", "Remove", danger: true));
        await questions.Tell("Couldn't save", "The disk is full.");
    }

    [Fact]
    public void APreviewKeepsItsKitStateInMemory() => Sta.Run(() =>
    {
        var home = dirs.Home();
        var log = new Log(home);
        using var backend = new Backend(home, Endpoints.Real, new MemorySecrets(), new Questions(), TimeProvider.System, log);
        var shell = new Shell(backend, log, preview: true);
        using var kit = shell.Kit;
        kit.Checked();
        Assert.False(Directory.Exists(home.Data));
    });

    [Fact]
    public void TheSecondStartGetsNoLockAndReachesTheFirst()
    {
        var home = dirs.Home();
        var names = StartOptions.Names(home);
        using var first = InstanceLock.TryTake(home);
        Assert.NotNull(first);
        Assert.Null(InstanceLock.TryTake(home));
        Sta.Run(async () =>
        {
            var told = new TaskCompletionSource();
            using var again = new SecondStart(told.SetResult, names);
            using var quit = new SecondStart(() => Assert.Fail("a second start is no quit"), StartOptions.QuitNames(names));
            Assert.True(await Task.Run(() => SecondStart.Tell(TimeSpan.FromSeconds(1), names)));
            await told.Task.WaitAsync(TimeSpan.FromSeconds(5));
        });
    }

    [Fact]
    public void TheSignInPagesAddressMayComeInQuotationMarks()
    {
        const string page = "https://claude.ai/oauth/authorize?code=true";
        Assert.Equal(page, SignInPage.Address([page]));
        Assert.Equal(page, SignInPage.Address(["\"" + page + "\""]));
        Assert.Null(SignInPage.Address(["\"--at-sign-in\""]));
    }

    [Fact]
    public void TheLogHoldsNoTextOfAnError()
    {
        var home = dirs.Home();
        var log = new Log(home);
        try { throw new InvalidOperationException("client@example.com", new IOException(@"C:\Users\someone")); }
        catch (Exception e) { log.Error("window", e); }
        var text = File.ReadAllText(home.File("log", "agents-monitor.log"));
        Assert.Contains("window | System.InvalidOperationException", text);
        Assert.Contains("System.IO.IOException", text);
        Assert.Contains(nameof(TheLogHoldsNoTextOfAnError), text);
        Assert.DoesNotContain("example.com", text);
        Assert.DoesNotContain("someone", text);
    }
}
