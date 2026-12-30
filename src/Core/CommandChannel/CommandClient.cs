using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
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
                PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly));
            // Connecting may wait for a starting server, but a sent request is never retried.
            await pipe.ConnectAsync(deadline.Token);
            if (OperatingSystem.IsWindows() && !IsOurs(pipe)) return CommandAnswer.Busy(call);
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
    /// <summary>
    /// The server's owner is this user, or the administrators. PipeOptions.CurrentUserOnly asks for the caller's default owner instead, and that
    /// differs between an elevated shell, an ordinary one and Git Bash, all of the same user.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool IsOurs(NamedPipeClientStream pipe)
    {
        using var user = WindowsIdentity.GetCurrent();
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return owner is not null && (owner == user.User || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    }
}
