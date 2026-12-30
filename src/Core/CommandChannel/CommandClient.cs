using System.IO.Pipes;
using System.Text.Json;

namespace AgentsMonitor;

public static class CommandClient
{
    public static async Task<CommandAnswer> Send(AppHome home, CommandCall call, TimeSpan timeout, CancellationToken stop = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(timeout);
        try
        {
            using var pipe = new NamedPipeClientStream(".", CommandPlace.PipeName(home), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            // Connecting may wait for a starting server, but a sent request is never retried.
            await pipe.ConnectAsync(deadline.Token);
            try { await CommandWire.WriteCall(pipe, call, deadline.Token); }
            catch (InvalidDataException) { return CommandAnswer.Error(call, 2, "usage", "The command request is too large."); }
            catch (IOException) { }  // A full server may already have written its reply and closed the connection.
            var answer = await CommandWire.ReadAnswer(pipe, deadline.Token);
            if (answer.V != CommandCall.Version || answer == CommandAnswer.Restart()) return CommandAnswer.Restart(call);
            if (answer == CommandAnswer.Busy()) return CommandAnswer.Busy(call);
            return answer;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return CommandAnswer.Busy(call);
        }
    }
}
