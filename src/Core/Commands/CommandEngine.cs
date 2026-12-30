using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;

namespace AgentsMonitor;

internal interface ICommandHost
{
    CommandState State();
    Task<bool> Commit(CommandState before, CommandState after, IReadOnlyDictionary<Guid, string> additions);
    Task Refresh(bool start = true);
    IReadOnlyList<UsageSample> RecentSamples() => [];
    Task<Account?> ReadFolder(string path, Provider provider);
    Task<bool?> OwnLoginKept(Guid id);
    Task<AccountImportPlan> PlanImport(AccountFile file, bool takeSettings);
    Task ApplyImport(AccountImportPlan plan, Func<Guid> makeId);
    Task<string> Export();
}

public sealed class CommandEngine(string? version = null, Func<Guid>? makeId = null, TimeProvider? time = null) : ICommandEngine
{
    private readonly Func<Guid> newId = makeId ?? Guid.NewGuid;
    private readonly TimeProvider clock = time ?? TimeProvider.System;

    public CommandRoute Route(CommandCall call)
    {
        try { return Route(new CommandArguments(call.Args), version); }
        catch (CommandFailure failure) { return new(failure.Answer(call)); }
    }

    private static CommandRoute Route(CommandArguments args, string? version)
    {
        if (args.Verb == "version") return new(new($"agents-monitor {version ?? "(development build)"}\n"));
        if (args.Help) return new(new(args.HelpText.ReplaceLineEndings("\n") + "\n"));
        CommandFileArgument? file = args.Action switch
        {
            "import" => new(CommandFileMode.Import, args.FileIndex),
            "export" when !args.Has("dry-run") => new(CommandFileMode.Export, args.FileIndex),
            _ => null
        };
        return new(NeedsApp: args.NeedsApp, Wait: args.Has("wait"), File: file);
    }

    public async Task<CommandAnswer> Saved(CommandCall call, byte[] state, string historyFile, CancellationToken stop)
    {
        var snapshot = CommandState.Decode(state);
        if (snapshot is null) return CommandProgram.NoSnapshot(call);
        var now = DateTimeOffset.UtcNow;
        var samples = await Samples(call, historyFile, now, stop);
        return await Run(call, snapshot, samples, now, "", stop: stop);
    }

    internal static async Task<IReadOnlyList<UsageSample>> Samples(CommandCall call, string path, DateTimeOffset now, CancellationToken stop)
    {
        if (LogVerb(call) != "history") return [];
        return await Task.Run(() => new UsageHistory(path).Load(now.AddDays(-UsageHistory.KeepDays)), stop);
    }

    internal async Task<CommandAnswer> Run(CommandCall call, CommandState? state, IReadOnlyList<UsageSample> history,
        DateTimeOffset now, string home, ICommandHost? host = null, CancellationToken stop = default)
    {
        try
        {
            if (call.V != CommandCall.Version) throw CommandFailure.Failed("Restart Agents Monitor.");
            var args = new CommandArguments(call.Args);
            if (Route(args, Json.Str(state?.Document, "version") ?? version).Immediate is { } local) return local;
            if (args.NeedsApp && host is null)
                return CommandAnswer.Error(call, 3, "not-running", "Agents Monitor is not running. Open it and try again.");
            state ??= host?.State();
            if (state is null || Json.Int(state.Document, "v") != CommandState.Version) return CommandProgram.NoSnapshot(call);
            if (args.NeedsApp && host is not null)
            {
                if (!state.Matches(host.State())) throw CommandFailure.Changed();
                if (args.Verb == "refresh") return await Refresh(args, state, now, host, stop);
                if (args.Action == "export") return new(await host.Export());
                if (args.Action == "import") return await Import(args, call, state, host);
                var edit = new CommandEdit(state);
                switch (args.Verb)
                {
                    case "settings": edit.Settings(args); break;
                    case "accounts": await edit.Accounts(args, call.Folder, home, host, newId); break;
                    case "keys": edit.Keys(args); break;
                    case "totals": edit.Totals(args, newId); break;
                    case "rules": edit.Rules(args, newId); break;
                }
                if (!state.Matches(host.State())) throw CommandFailure.Changed();
                edit.CheckProtection(args.Has("dry-run"));
                bool saved = true;
                if (!args.Has("dry-run") && !JsonNode.DeepEquals(edit.State.Document, state.Document))
                {
                    stop.ThrowIfCancellationRequested();
                    saved = await host.Commit(state, edit.State, edit.Additions);
                    if (edit.Additions.Count > 0) _ = host.Refresh();
                }
                return edit.Answer(args, saved);
            }

            var samples = history.Count == 0 && args.Verb is "room" or "accounts" ? host?.RecentSamples() ?? [] : history;
            var readers = new CommandReaders(state, args, samples, now, host is not null);
            return args.Verb switch
            {
                "status" => readers.Status(), "room" => readers.Room(), "accounts" => readers.Accounts(),
                "history" => readers.History(), "alerts" => readers.Alerts(), "keys" => readers.Keys(),
                "totals" => readers.Totals(), "rules" => readers.Rules(), "settings" => readers.Settings(),
                _ => throw CommandFailure.Usage("Use --help.")
            };
        }
        catch (CommandFailure failure) { return failure.Answer(call); }
        catch (AccountFileException failure) { return ImportFailure(failure).Answer(call); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return CommandAnswer.Busy(call); }
        catch (Exception) { return CommandFailure.Failed("The command could not be completed.").Answer(call); }
    }

    private async Task<CommandAnswer> Refresh(CommandArguments args, CommandState state, DateTimeOffset now, ICommandHost host, CancellationToken stop)
    {
        bool preview = args.Has("dry-run");
        bool wait = args.Has("wait") && !preview;
        bool paused = state.Accounts.Count > 0 && state.Profiles.All(a => Epoch(a["retryAt"]) > now) &&
            state.Keys.Count == 0 && Json.Bool(state.Document, "managementKeySet") == false &&
            Json.Str(state.Document["sources"], "anthropic") == "off" && !JsonNode.DeepEquals(state.Settings["keys.anthropicConnected"], Secret(true));
        string? reason = state.Refreshing ? "already-running" :
            state.LastAt is { } last && now >= last && now - last < AppStore.MinRefreshInterval ? "just-checked" :
            paused ? "all-paused" : null;
        bool started = !preview && reason is null;
        var timeout = TimeSpan.FromSeconds(90);
        if (started || wait && state.Refreshing)
        {
            var task = host.Refresh(start: started);
            if (wait)
                try { await task.WaitAsync(timeout, clock, stop); }
                catch (TimeoutException) { reason = "still-checking"; }
        }
        var current = wait ? host.State() : state;
        var result = Obj(("started", started), ("reason", reason), ("lastAt", Date(current.LastAt)));
        return Answer(args, result, (reason switch
        {
            "just-checked" => "Just checked.", "already-running" => "A check is already running.",
            "still-checking" => "The check is not finished yet.", "all-paused" => "All accounts are paused.",
            _ => preview ? "Would request a check." : "Check requested."
        }) + "\n");
    }

    internal static CommandAnswer Answer(CommandArguments args, JsonNode? value, string text) =>
        new(args.Json ? Write(value) + "\n" : text);

    public static string LogVerb(CommandCall call) => call.Args.FirstOrDefault() is { } first &&
        AccountFile.AsciiFold(first) is ("status" or "room" or "accounts" or "history" or "alerts" or "keys" or "totals" or "rules" or "settings" or "refresh") and var verb
        ? verb : "unknown";

    internal static JsonObject Account(string token, CommandState state) => Match(token, state.Accounts, "account",
        CommandState.Id, a => Json.Str(a, "name"), CommandState.PrivateAccount);

    internal static JsonObject Key(string token, CommandState state) => Match(token, state.Keys, "key",
        CommandState.Ref, key => Json.Str(key, "name"), key => PrivateName(Json.Str(key, "name")) ?? "Key");

    internal static JsonObject Match(string token, JsonArray items, string noun, Func<JsonObject, string> id,
        Func<JsonObject, string?> name, Func<JsonObject, string> shown)
    {
        string key = AccountFile.AsciiFold(token);
        var rows = items.OfType<JsonObject>();
        var exact = rows.Where(row => AccountFile.AsciiFold(id(row)) == key).ToArray();
        if (exact.Length == 1) return exact[0];
        bool prefix = System.Text.Encoding.UTF8.GetByteCount(key) >= 4;
        var matches = rows.Where(row => name(row) is { } label && AccountFile.AsciiFold(label) == key ||
            prefix && AccountFile.AsciiFold(id(row)).StartsWith(key, StringComparison.Ordinal)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new CommandFailure("unknown", $"No matching {noun}."),
            _ => throw new CommandFailure("ambiguous", $"More than one {noun} matches: {string.Join(", ", matches.Select(row => $"{shown(row)} ({id(row)})"))}.")
        };
    }

    internal static CommandSettings.Entry Setting(string token, CommandState state)
    {
        string key = AccountFile.AsciiFold(token);
        var available = CommandSettings.Entries.Where(entry => entry.Available(state)).ToArray();
        var exact = available.FirstOrDefault(entry => AccountFile.AsciiFold(entry.Key) == key);
        if (exact is not null) return exact;
        var nearest = available.MinBy(entry => Distance(key, AccountFile.AsciiFold(entry.Key)));
        throw new CommandFailure("unknown", "Unknown setting." + (nearest is null ? "" : $" Did you mean {nearest.Key}?"));
    }

    private static int Distance(string lhs, string rhs)
    {
        var target = System.Text.Encoding.UTF8.GetBytes(rhs);
        var previous = Enumerable.Range(0, target.Length + 1).ToArray();
        int index = 0;
        foreach (byte a in System.Text.Encoding.UTF8.GetBytes(lhs).Take(256))
        {
            var next = new int[previous.Length];
            next[0] = ++index;
            for (int j = 0; j < target.Length; j++)
                next[j + 1] = Math.Min(Math.Min(next[j] + 1, previous[j + 1] + 1), previous[j] + (a == target[j] ? 0 : 1));
            previous = next;
        }
        return previous[^1];
    }

    private static CommandFailure ImportFailure(AccountFileException exception) => exception.Error switch
    {
        AccountFileError.Busy => new("busy", exception.Message),
        AccountFileError.Backup or AccountFileError.Save or AccountFileError.Write or AccountFileError.Stale or AccountFileError.NoUndo
            => CommandFailure.Failed(exception.Message),
        _ => CommandFailure.Invalid(exception.Message)
    };

    private async Task<CommandAnswer> Import(CommandArguments args, CommandCall call, CommandState state, ICommandHost host)
    {
        if (call.Input is null) throw CommandFailure.Invalid("Couldn't read the account file.");
        var file = AccountFile.Read(System.Text.Encoding.UTF8.GetBytes(call.Input));
        var plan = await host.PlanImport(file, !args.Has("accounts-only"));
        var preview = new CommandEdit(state);
        preview.Import(plan);
        var answer = preview.Answer(args);
        if (args.Has("dry-run")) return answer;
        try
        {
            if (!state.Matches(host.State())) throw CommandFailure.Changed();
            preview.CheckProtection(false);
            if (plan.HasChanges) await host.ApplyImport(plan, newId);
            if (plan.Additions.Count > 0) _ = host.Refresh();
            return answer;
        }
        catch (Exception ex)
        {
            var failure = ex switch
            {
                CommandFailure command => command, AccountFileException account => ImportFailure(account),
                _ => CommandFailure.Failed("The account file could not be applied.")
            };
            var refusal = failure.Answer(call);
            return answer with { Err = refusal.Err, Exit = refusal.Exit };
        }
    }
}
