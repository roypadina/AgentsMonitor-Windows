using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentsMonitor.Tests;

public sealed class CommandEndToEndTests
{
    [Fact]
    public Task BuiltProgramUsesTheLivePipeAndTheClosedSnapshot() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var root = dirs.New();
        var home = AppHome.Test(root);
        Directory.CreateDirectory(home.UserHome);
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var account = new Account { Name = "fixture@example.invalid", Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude-work")) };
        var snapshot = new UsageSnapshot([new LimitInfo("session", 28, resetsAt: clock.GetUtcNow().AddHours(2))], null, clock.GetUtcNow());
        var store = KitStore.Create(home, clock, new Dictionary<Guid, UsageSnapshot?> { [account.Id] = snapshot });
        var host = store.Commands("1.0");
        Task<CommandAnswer> Run(params string[] args) => RunCli(root, args);
        Assert.Equal(3, (await Run("status", "--json")).Exit);

        using (var held = InstanceLock.TryTake(home))
        {
            Assert.NotNull(held);
            store.CommandState = host.Snapshot;
            await store.SetAccounts([account], []);
            await store.Refresh(force: true);
            var context = SynchronizationContext.Current!;
            await using var server = new CommandServer(home, call =>
            {
                var answer = new TaskCompletionSource<CommandAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
                context.Post(async _ =>
                {
                    try { answer.SetResult(await host.Run(call)); }
                    catch (Exception ex) { answer.SetException(ex); }
                }, null);
                return answer.Task;
            });
            try
            {
                var status = await Run("status");
                Assert.Equal(0, status.Exit);
                Assert.StartsWith("Agents Monitor is running. 1 of 1 accounts have room.\n", status.Out);
                var room = await Run("room", "--json");
                Assert.Equal(0, room.Exit);
                Assert.Equal(72, Json.Int(Json.Arr(Json.Parse(room.Out), "usable")![0], "roomPercent"));
                Assert.DoesNotContain(account.Name, room.Out);
                var set = await Run("settings", "set", "app.pollSeconds", "60", "look.cardGap", "4", "--json");
                Assert.Equal(0, set.Exit);
                Assert.Equal(60, store.Settings.PollSeconds);
                Assert.Equal(4, store.Settings.Look.CardGap);
                var refused = await Run("settings", "set", "app.pollSeconds", "180", "alerts.enabled", "off", "--json");
                Assert.Equal(1, refused.Exit);
                Assert.Contains("\"protected\"", refused.Err);
                Assert.Equal(60, store.Settings.PollSeconds);
                Assert.True(store.Settings.AlertsEnabled);
                store.Settings = store.Settings with { CommandsMayChangeProtected = true };
                Assert.Equal(0, (await Run("settings", "set", "alerts.enabled", "off")).Exit);
                Assert.False(store.Settings.AlertsEnabled);
                Assert.Equal(1, (await Run("settings", "set", "alerts.ntfyToken", "fixture-value")).Exit);

                const string export = "example export.json";
                Assert.Equal(0, (await Run("settings", "export", export)).Exit);
                var text = await File.ReadAllBytesAsync(Path.Combine(root, export));
                Assert.NotNull(AccountFile.Read(text));
                Assert.DoesNotContain(account.Name, Encoding.UTF8.GetString(text));
                Assert.Equal(1, (await Run("settings", "export", export)).Exit);
                Assert.Equal(1, (await Run("settings", "export", home.File("export.json"))).Exit);
                Assert.Equal(0, (await Run("settings", "import", export, "--dry-run")).Exit);
                Assert.Equal(0, (await Run("settings", "set", "app.pollSeconds", "180")).Exit);
                Assert.Equal(new CommandAnswer("180\n"), await Run("settings", "get", "app.pollSeconds"));
                Assert.Equal(0, (await Run("settings", "import", export, "--yes")).Exit);
                Assert.Equal(new CommandAnswer("60\n"), await Run("settings", "get", "app.pollSeconds"));
                await store.SetAccounts([account with { Name = "Work" }], []);
            }
            finally { await store.Stop(); }
        }

        var statusAfterStop = await Run("status", "--json");
        Assert.Equal(0, statusAfterStop.Exit);
        var savedStatus = Json.Parse(statusAfterStop.Out);
        Assert.False(Json.Bool(savedStatus, "running"));
        Assert.Equal(60, Json.Int(Json.At(savedStatus, "polling"), "everySeconds"));

        var offline = await Run("room", "--json");
        Assert.Equal(0, offline.Exit);
        var other = Json.Arr(Json.Parse(offline.Out), "other")![0];
        Assert.Equal("closed-app", Json.Str(other, "why"));
        Assert.Equal(72, Json.Int(other, "roomPercent"));
        Assert.Equal(new CommandAnswer("60\n"), await Run("settings", "get", "app.pollSeconds"));
        Assert.Equal(3, (await Run("settings", "set", "app.pollSeconds", "300")).Exit);
        var saved = await File.ReadAllTextAsync(home.File(CommandPlace.StateFileName));
        Assert.DoesNotContain(home.UserHome, saved);
        Assert.Contains("~/.claude-work", saved);
    });

    private static async Task<CommandAnswer> RunCli(string root, string[] args)
    {
        string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment[CommandPlace.HomeVariable] = root;
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "command-cli", "agents-monitor.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        return new(await output, await error, process.ExitCode);
    }
}
