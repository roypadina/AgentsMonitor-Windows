using System.Security;
using System.Text;
using System.Text.Json;

namespace AgentsMonitor;

public enum CommandFileMode { Import, Export }

public sealed record CommandFileArgument(CommandFileMode Mode, int Index);

/// <summary>The result of parsing locally. The engine owns command syntax and wording; the program owns all user file I/O.</summary>
public sealed record CommandRoute(CommandAnswer? Immediate = null, bool NeedsApp = false, bool Wait = false, CommandFileArgument? File = null);

public interface ICommandEngine
{
    CommandRoute Route(CommandCall call);
    Task<CommandAnswer> Saved(CommandCall call, byte[] state, string historyFile, CancellationToken stop);
}

/// <summary>The terminal side, independent of Console and of the app's settings and sign-in stores.</summary>
public sealed class CommandProgram(ICommandEngine engine)
{
    internal const int MaxInputBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public async Task<int> Run(string[] args, Stream input, TextWriter stdout, TextWriter stderr, string folder, string? homeVariable, bool debugBuild)
    {
        var call = new CommandCall(args, null, folder);
        CommandAnswer answer;
        try
        {
            if (homeVariable is not null || debugBuild) _ = CommandPlace.Home(homeVariable, debugBuild);
            var route = engine.Route(call);
            var budget = route.Wait ? TimeSpan.FromSeconds(95) : TimeSpan.FromMilliseconds(9750);
            using var deadline = new CancellationTokenSource(budget);
            answer = route.Immediate ?? await Invoke(call, route, input, CommandPlace.Home(homeVariable, debugBuild), budget, deadline.Token)
                .WaitAsync(deadline.Token);
        }
        catch (ArgumentException ex)
        {
            answer = CommandAnswer.Error(call, 2, "usage", ex.Message);
        }
        catch (OperationCanceledException) { answer = CommandAnswer.Busy(call); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or JsonException)
        {
            answer = CommandAnswer.Error(call, 1, "failed", "The command could not complete.");
        }

        try
        {
            await stdout.WriteAsync(answer.Out);
            await stdout.FlushAsync();
            await stderr.WriteAsync(answer.Err);
            await stderr.FlushAsync();
            return answer.Exit;
        }
        catch (IOException) { return 0; }  // A shell pipeline can finish reading before the command finishes writing.
    }

    private async Task<CommandAnswer> Invoke(CommandCall call, CommandRoute route, Stream input, AppHome home, TimeSpan budget, CancellationToken stop)
    {
        bool running = !InstanceLock.IsFree(home);
        if (!running && route.NeedsApp)
            return CommandAnswer.Error(call, 3, "not-running", "Agents Monitor is not running. Open it and try again.");

        string? output = null;
        if (route.File is { } file)
        {
            var path = call.Args[file.Index];
            try
            {
                if (path != "-")
                {
                    string full = UserFile(path, call.Folder, home, out bool exists);
                    if (file.Mode == CommandFileMode.Export)
                    {
                        if (exists) return OutputError(call);
                        output = full;
                    }
                    else
                    {
                        if (!exists) return InputError(call);
                        using var source = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
                        call = call with { Input = await ReadInput(source, stop) };
                    }
                    var arguments = (string[])call.Args.Clone();
                    arguments[file.Index] = "-";
                    call = call with { Args = arguments };
                }
                else if (file.Mode == CommandFileMode.Import)
                    call = call with { Input = await ReadInput(input, stop) };
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or SecurityException)
            {
                return file.Mode == CommandFileMode.Import ? InputError(call) : OutputError(call);
            }
        }

        stop.ThrowIfCancellationRequested();
        CommandAnswer answer;
        if (running)
        {
            answer = await CommandClient.Send(home, call, budget, stop);
        }
        else
        {
            var snapshot = home.File(CommandPlace.StateFileName);
            var history = home.File("history.jsonl");
            if (!AccountFile.SafeItem(snapshot, directory: false, out var found) || !found)
                return NoSnapshot(call);
            // The engine checks the snapshot's schema version. Its only other offline source is history.
            var state = await File.ReadAllBytesAsync(snapshot, stop);
            if (!InstanceLock.IsFree(home)) return CommandAnswer.Busy(call);
            if (!AccountFile.SafeItem(history, directory: false, out _))
                return CommandAnswer.Error(call, 1, "failed", "The history file could not be opened safely.");
            answer = await engine.Saved(call, state, history, stop);
        }

        if (output is null || answer.Exit != 0) return answer;
        stop.ThrowIfCancellationRequested();
        return await WriteExport(call, answer, output, stop);
    }

    internal static CommandAnswer NoSnapshot(CommandCall call) => CommandAnswer.Error(call, 3, "not-running", "Open Agents Monitor once and try again.");

    private static string UserFile(string path, string folder, AppHome home, out bool exists)
    {
        string original = Path.GetFullPath(path, folder);
        string full = CommandPlace.Resolve(original);
        var data = CommandPlace.Resolve(home.Data);
        var app = CommandPlace.Resolve(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        if (Path.GetFileName(app).Equals("bin", CommandPlace.Comparison)) app = Path.GetDirectoryName(app)!;
        if (full.Equals(data, CommandPlace.Comparison) || CommandPlace.Under(full, data) ||
            full.Equals(app, CommandPlace.Comparison) || CommandPlace.Under(full, app)) throw new IOException();
        if (!AccountFile.SafeItem(original, directory: false, out exists)) throw new IOException();
        return full;
    }

    private static CommandAnswer InputError(CommandCall call) =>
        CommandAnswer.Error(call, 2, "usage", "Couldn't read the input as UTF-8 (2 MB at most).");

    private static CommandAnswer OutputError(CommandCall call) =>
        CommandAnswer.Error(call, 1, "failed", "Couldn't create the output file. Choose a new file outside the app's folders.");

    private static async Task<string> ReadInput(Stream input, CancellationToken stop)
    {
        var buffer = new byte[8192];
        using var bytes = new MemoryStream();
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(), stop);
            if (read == 0) return Utf8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
            if (bytes.Length + read > MaxInputBytes) throw new IOException();
            bytes.Write(buffer, 0, read);
        }
    }

    private static async Task<CommandAnswer> WriteExport(CommandCall call, CommandAnswer answer, string path, CancellationToken stop)
    {
        bool created = false, complete = false;
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: true))
            {
                created = true;
                await file.WriteAsync(Utf8.GetBytes(answer.Out), stop);
                await file.FlushAsync(stop);
            }
            complete = true;
            return answer with { Out = "" };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or SecurityException)
        {
            return OutputError(call);
        }
        finally
        {
            if (created && !complete)
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
