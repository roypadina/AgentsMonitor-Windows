using System.IO.Pipes;

namespace AgentsMonitor;

public sealed class CommandServer : IAsyncDisposable
{
    private const int Clients = 8;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private readonly Lock gate = new();
    private readonly string name;
    private readonly Func<CommandCall, Task<CommandAnswer>> engine;
    private readonly TimeSpan requestTimeout;
    private readonly CancellationTokenSource closing = new();
    private readonly HashSet<Task> pending = [];
    private readonly Task listening;
    private Task? closed;

    public CommandServer(AppHome home, Func<CommandCall, Task<CommandAnswer>> engine, TimeSpan? requestTimeout = null)
    {
        name = CommandPlace.PipeName(home);
        this.engine = engine;
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5);
        var first = Open(first: true);
        listening = Task.Run(() => Listen(first));  // never on the window's thread
    }

    private NamedPipeServerStream Open(bool first = false) =>
        new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

    private async Task Listen(NamedPipeServerStream listener)
    {
        NamedPipeServerStream? waiting = listener;
        try
        {
            while (!closing.IsCancellationRequested)
            {
                var pipe = waiting ??= Open();
                try { await pipe.WaitForConnectionAsync(closing.Token); }
                catch (IOException)
                {
                    // The client was gone before it was served. Open the next instance first, so the name stays owned.
                    waiting = Open();
                    pipe.Dispose();
                    continue;
                }
                Task? overflow = null;
                lock (gate)
                {
                    if (closing.IsCancellationRequested) break;
                    // Reserve the next instance before handing off the connected one, so the name stays owned.
                    waiting = Open();
                    pending.RemoveWhere(job => job.IsCompleted);
                    if (pending.Count < Clients) pending.Add(Serve(pipe));
                    else overflow = RejectBusy(pipe);
                }
                if (overflow is not null) await overflow;
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        finally { waiting?.Dispose(); }
    }

    private async Task RejectBusy(NamedPipeServerStream pipe)
    {
        using (pipe) await Reply(pipe, CommandAnswer.Busy());
    }

    private async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            CommandCall? call = null;
            CommandAnswer answer;
            try
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
                read.CancelAfter(requestTimeout);
                call = await CommandWire.ReadCall(pipe, read.Token);
                bool accepted;
                lock (gate) accepted = !closing.IsCancellationRequested;
                if (!accepted) return;
                answer = call.V != CommandCall.Version ? CommandAnswer.Restart() : await engine(call);
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested && call is null) { return; }
            catch (IOException) when (call is null) { return; }
            catch (Exception)
            {
                answer = CommandAnswer.Error(call, 1, "failed", call is null ? "Invalid or incomplete command request." : "The command failed.");
            }

            await Reply(pipe, answer);
        }
    }

    private static async Task Reply(NamedPipeServerStream pipe, CommandAnswer answer)
    {
        using var deadline = new CancellationTokenSource(WriteTimeout);
        try
        {
            try { await CommandWire.WriteAnswer(pipe, answer, deadline.Token); }
            catch (InvalidDataException)
            {
                await CommandWire.WriteAnswer(pipe, CommandAnswer.Error(null, 1, "failed", "The command answer is too large."), deadline.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }  // The client can leave an accepted call running.
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (closed is null)
            {
                closing.Cancel();
                closed = Task.Run(Join);
            }
            return new(closed);
        }
    }

    private async Task Join()
    {
        try { await listening; }
        finally
        {
            try { await Task.WhenAll(pending); }
            finally { closing.Dispose(); }
        }
    }
}
