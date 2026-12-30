using AgentsMonitor.Tests;

namespace AgentsMonitor.Headless;

/// <summary>The shell checks hold stdin open for the life of a real command server.</summary>
internal static class CommandHostFixture
{
    public static Task Run() => OneThread.Run(async () =>
    {
        var root = Environment.GetEnvironmentVariable(CommandPlace.HomeVariable)
            ?? throw new InvalidOperationException("The command fixture needs a made-up home.");
        var home = AppHome.Test(root);
        if (Directory.Exists(home.UserHome) || Directory.Exists(home.Data))
            throw new InvalidOperationException("The command fixture needs new home and data folders.");
        Directory.CreateDirectory(home.UserHome);
        using var held = InstanceLock.TryTake(home) ?? throw new IOException("The command fixture is already running.");
        await using var rig = new Rig(home);
        rig.SignIn(".claude", "FAKE-command", "command", "fixture@example.invalid");
        rig.Server.Json("claude/usage", rig.Usage(28));
        var app = rig.NewApp();
        var host = app.Store.Commands("1.0", app.Profiles);
        app.Store.CommandState = host.Snapshot;
        await rig.Started(app);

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

        Console.WriteLine("ready");
        await Task.Run(Console.ReadLine);
    });
}
