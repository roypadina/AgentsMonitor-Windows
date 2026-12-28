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
        using var root = names.Root;
        var startup = new StartWithWindows(keys: names);
        try
        {
            startup.TurnOn();
            using var run = root.OpenSubKey(ShellKeys.Run)!;
            Assert.NotNull(run.GetValue(names.AppName));

            Sta.Run(() => Assert.Equal(0, Cleanup.Run(home)));

            Assert.Null(run.GetValue(names.AppName));
            Assert.Equal("{}", File.ReadAllText(home.File("state.json")));
            Assert.False(Directory.Exists(signIn));
        }
        finally { startup.TurnOff(); }
    }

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
