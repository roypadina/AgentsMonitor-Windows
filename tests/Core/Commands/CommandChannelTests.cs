using System.IO.Pipes;

namespace AgentsMonitor.Tests;

public sealed class CommandChannelTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void MadeUpHomeResolvesParentsAndRejectsEscapingChildren()
    {
        if (OperatingSystem.IsWindows()) return;  // Windows.Tests uses junctions without requiring Developer Mode.
        using var dirs = new TestDirs();
        var folder = dirs.New();
        var target = dirs.New();
        var alias = Path.Combine(folder, "alias");
        Directory.CreateSymbolicLink(alias, target);
        Assert.Equal(CommandPlace.Home(target, false).Data, CommandPlace.Home(alias, false).Data);

        Directory.CreateSymbolicLink(Path.Combine(target, "data"), folder);
        Assert.Throws<ArgumentException>(() => CommandPlace.Home(alias, false));
        Assert.Throws<ArgumentException>(() => CommandPlace.Home("", false));
        Assert.Throws<ArgumentException>(() => CommandPlace.Home(null, true));
    }

    [Fact]
    public void ProbeDoesNotCreateAFileAndSeesAnExistingLock()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        Assert.True(InstanceLock.IsFree(home));
        Assert.False(Directory.Exists(home.Data));
        using (var held = InstanceLock.TryTake(home))
        {
            Assert.NotNull(held);
            Assert.False(InstanceLock.IsFree(home));
        }
        Assert.True(InstanceLock.IsFree(home));
        using var again = InstanceLock.TryTake(home);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task CallsUseJsonLinesAndVersionMismatchIsRefused()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var call = new CommandCall(["status", "--json"], "a\nb", home.UserHome);
        await using var server = new CommandServer(home, received =>
        {
            Assert.Equal(call.Args, received.Args);
            Assert.Equal(call.Input, received.Input);
            Assert.Equal(call.Folder, received.Folder);
            return Task.FromResult(new CommandAnswer("ok\n"));
        });

        Assert.Equal(new CommandAnswer("ok\n"), await CommandClient.Send(home, call, Timeout));
        using var pipe = await Connect(home);
        await pipe.WriteAsync("""{"v":2,"args":["status"],"input":null,"folder":"fixture"}"""u8.ToArray());
        await pipe.WriteAsync("\n"u8.ToArray());
        var answer = await Read(pipe);
        Assert.Equal(1, answer.Exit);
        Assert.Contains("restart Agents Monitor", answer.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PartialAndOversizedRequestsDoNotRun()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        int calls = 0;
        Task<CommandAnswer> Count(CommandCall call)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new CommandAnswer());
        }

        await using (var server = new CommandServer(home, Count, requestTimeout: TimeSpan.FromMilliseconds(300)))
        using (var half = await Connect(home))
        {
            await half.WriteAsync("{\"v\":1"u8.ToArray());
            Assert.Equal(1, (await Read(half)).Exit);
        }

        await using (var server = new CommandServer(home, Count))
        using (var large = await Connect(home))
        {
            var bytes = new byte[CommandWire.MaxLineBytes - 1];
            Array.Fill(bytes, (byte)' ');
            await large.WriteAsync(bytes);
            await large.WriteAsync(" "u8.ToArray());  // The limit includes the LF.
            Assert.Equal(1, (await Read(large)).Exit);
        }
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task NinthClientIsBusyAndQuitJoinsAcceptedCallsAfterClientsLeave()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var eight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int accepted = 0;
        var server = new CommandServer(home, async _ =>
        {
            if (Interlocked.Increment(ref accepted) == 8) eight.SetResult();
            await finish.Task;
            return new();
        });
        var clients = new List<NamedPipeClientStream>();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                var client = await Connect(home);
                clients.Add(client);
                await CommandWire.WriteCall(client, new(["status"], null, home.UserHome), default);
            }
            await eight.Task.WaitAsync(Timeout);
            var busy = await CommandClient.Send(home, new(["status", "--json"], null, home.UserHome), Timeout);
            Assert.Equal(1, busy.Exit);
            Assert.Contains("\"busy\"", busy.Err);
            clients[0].Dispose();
            var quitting = server.DisposeAsync().AsTask();
            Assert.False(quitting.IsCompleted);
            finish.SetResult();
            await quitting.WaitAsync(Timeout);
            Assert.Equal(8, accepted);
        }
        finally
        {
            finish.TrySetResult();
            foreach (var client in clients) client.Dispose();
            await server.DisposeAsync();
        }
        await using var restarted = new CommandServer(home, _ => Task.FromResult(new CommandAnswer("back")));
        Assert.Equal("back", (await CommandClient.Send(home, new(["status"], null, home.UserHome), Timeout)).Out);
    }

    [Fact]
    public async Task ClientsThatHangUpAtOnceDoNotEndTheChannel()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        await using var server = new CommandServer(home, _ => Task.FromResult(new CommandAnswer("still here")));
        for (int i = 0; i < 40; i++) (await Connect(home)).Dispose();
        CommandAnswer answer;
        var patience = System.Diagnostics.Stopwatch.StartNew();
        do answer = await CommandClient.Send(home, new(["status"], null, home.UserHome), Timeout);
        while (answer.Out != "still here" && patience.Elapsed < Timeout);  // Hung-up clients may fill the eight places for a moment.
        Assert.Equal("still here", answer.Out);
    }

    private static async Task<NamedPipeClientStream> Connect(AppHome home)
    {
        var pipe = new NamedPipeClientStream(".", CommandPlace.PipeName(home), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync((int)Timeout.TotalMilliseconds);
        return pipe;
    }

    private static async Task<CommandAnswer> Read(Stream pipe)
    {
        using var stop = new CancellationTokenSource(Timeout);
        return await CommandWire.ReadAnswer(pipe, stop.Token);
    }
}
