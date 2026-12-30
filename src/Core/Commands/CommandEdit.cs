using System.Globalization;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;
using static AgentsMonitor.CommandState;
using static AgentsMonitor.CommandSettings;

namespace AgentsMonitor;

internal sealed partial class CommandEdit(CommandState before)
{
    private sealed record Difference(string Key, JsonNode? Old, JsonNode? New, bool Protected);
    private readonly List<Difference> differences = [];
    private readonly List<string> notes = [];
    public CommandState State { get; } = before.Clone();
    public Dictionary<Guid, string> Additions { get; } = [];

    private void Record(string key, JsonNode? old, JsonNode? value, Protection protection = Protection.No)
    {
        if (!JsonNode.DeepEquals(old, value)) differences.Add(new(key, Copy(old), Copy(value), Protects(protection, old, value)));
    }

    public void CheckProtection(bool dryRun)
    {
        if (!dryRun && StoredJson.Boolean(State.Settings["commands.allowProtected"]) != true &&
            differences.FirstOrDefault(d => d.Protected) is { } guarded)
            throw CommandFailure.Protected(guarded.Key);
    }

    public CommandAnswer Answer(CommandArguments args, bool saved = true)
    {
        if (!saved) notes.Add("Not saved to disk yet. The app will try again.");
        var messages = args.Has("dry-run") ? notes.Concat(differences.Where(d => d.Protected).Select(d => $"Protected: {d.Key}.")) : notes;
        var lines = differences.Count == 0 ? ["no changes"] : differences.Select(d => $"{d.Key}: {Text(d.Old)} → {Text(d.New)}");
        return CommandEngine.Answer(args, Obj(("changes", Arr(differences, d => Obj(("key", d.Key), ("old", d.Old), ("new", d.New)))),
            ("notes", Arr(messages, m => m))), CommandText.Join(lines.Concat(messages)));
    }

    public void Settings(CommandArguments args)
    {
        var entries = args.Action == "set"
            ? args.Words.Chunk(2).Select(pair => (Entry: CommandEngine.Setting(pair[0], State), Input: (string?)pair[1])).ToArray()
            : (args.Has("all") ? Entries.Where(e => e.Available(State) && e.Key != "commands.allowProtected" && e.Type != "secret")
                : args.Words.Select(word => CommandEngine.Setting(word, State))).Select(entry => (Entry: entry, Input: (string?)null)).ToArray();
        var keys = entries.Select(pair => pair.Entry.Key).ToHashSet(StringComparer.Ordinal);
        const string login = "app.openAtLogin";
        if (keys.Contains(login) && keys.Count != 1 && !args.Has("all"))
            throw CommandFailure.Invalid("Set app.openAtLogin in a command by itself.");
        if (args.Has("all") && StoredJson.Boolean(State.Settings[login]) == true &&
            entries.Any(pair => pair.Entry.Key != login && !JsonNode.DeepEquals(pair.Entry.Value(State), pair.Entry.Default)))
            throw CommandFailure.Invalid("Reset app.openAtLogin by itself first.");

        foreach (var (entry, input) in entries)
        {
            if (entry.Key == "commands.allowProtected") throw CommandFailure.Invalid("Change commands.allowProtected in Settings › General.");
            if (entry.Type == "secret") throw CommandFailure.Invalid($"Change {entry.Key} in {Text(entry.Allowed)}.");
            var old = entry.Value(State);
            var value = input is null ? entry.Default : entry.Parse(input, State);
            if (JsonNode.DeepEquals(old, value)) continue;
            if (entry.Key == "alerts.ntfyServer" && !JsonNode.DeepEquals(State.Settings["alerts.ntfyToken"], Secret(false)))
                throw CommandFailure.Invalid("Change alerts.ntfyServer in Settings › Alerts › ntfy while an access token is set or its presence is unknown.");
            State.Settings[entry.Key] = Copy(value);
            Record(entry.Key, old, value, entry.Guard);
        }
        if (keys.Contains("alerts.warningPercent") || keys.Contains("alerts.criticalPercent"))
        {
            var defaults = new Settings().Thresholds;
            int warning = StoredJson.WholeInt(State.Settings["alerts.warningPercent"]) ?? defaults.Warning;
            int critical = StoredJson.WholeInt(State.Settings["alerts.criticalPercent"]) ?? defaults.Critical;
            if (warning >= critical) throw CommandFailure.Invalid("The warning percentage must stay below the critical percentage.");
        }
    }

    public async Task Accounts(CommandArguments args, string folder, string home, ICommandHost host, Func<Guid> makeId)
    {
        if (args.Action == "add") { await AddAccount(args, folder, home, host, makeId); return; }
        var account = CommandEngine.Account(args.Words[0], State);
        int index = State.Accounts.IndexOf(account);
        string key = "accounts." + Id(account);
        switch (args.Action)
        {
            case "rename":
                Rename(account, key, Name(args.Words[1]), PrivateAccount);
                break;
            case "move":
                int target = Position(args, index, State.Accounts.Count, token => State.Accounts.IndexOf(CommandEngine.Account(token, State)));
                Move(State.Accounts, index, target);
                Record(key + ".position", index + 1, target + 1);
                break;
            case "set":
                SetPlacement(args, account, key);
                SetFlag(args, account, key, "desktop-alerts", "desktopAlerts", Protection.Off);
                SetFlag(args, account, key, "ntfy-alerts", "ntfyAlerts", Protection.Yes);
                break;
            case "remove":
                if (account["folder"] is null || await host.OwnLoginKept(Json.Id(account["id"])!.Value) != false)
                    throw CommandFailure.Invalid("Remove it in the app.");
                State.Accounts.RemoveAt(index);
                Record(key, PrivateAccount(account), null, Protection.Yes);
                break;
        }
    }

    private async Task AddAccount(CommandArguments args, string folder, string home, ICommandHost host, Func<Guid> makeId)
    {
        string input = args.Words[0];
        if (input.Length == 0 || input.Contains('\0')) throw CommandFailure.Invalid("Choose a profile folder with its own sign-in.");
        string expanded = input == "~" ? home : input.StartsWith("~/", StringComparison.Ordinal) ? home + Path.DirectorySeparatorChar + input[2..] : input;
        string full;
        try { full = Path.GetFullPath(expanded, folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        { throw CommandFailure.Invalid("Choose a profile folder with its own sign-in."); }
        var leaf = AccountFile.AsciiFold(Path.GetFileName(Path.TrimEndingDirectorySeparator(full)));
        var provider = args["provider"] is { } raw ? Providers.Parse(ParseProvider(raw)) ??
            throw CommandFailure.Invalid("Choose claude or openai.") : leaf == ".codex" || leaf.StartsWith(".codex-", StringComparison.Ordinal) ? Provider.Codex : Provider.Claude;
        if (provider == Provider.Gemini) throw CommandFailure.Invalid("Add Gemini in the app.");
        string? explicitName = args["name"] is { } label ? Name(label) : null;
        var added = await host.ReadFolder(full, provider);
        if (added?.Provider != provider || added.LocalPath is not { } path)
            throw CommandFailure.Invalid($"No usable {provider.DisplayName()} sign-in was found in that folder.");
        string? shownFolder = DisplayPath(path, home);
        string? email = added.LoginEmail ?? (added.Name.Contains('@') ? added.Name : null);
        var matching = State.Profiles.Where(a => Json.Str(a, "provider") == provider.Stored()).ToArray();
        if (matching.Any(a => shownFolder?.StartsWith('~') == true && Json.Str(a, "folder") == shownFolder ||
            provider == Provider.Claude && email is not null && new[] { Json.Str(a, "email"), Json.Str(a, "name") }.OfType<string>()
                .Any(word => AccountFile.AsciiFold(word) == AccountFile.AsciiFold(email))))
            throw CommandFailure.Invalid("This profile is already monitored.");
        if (provider == Provider.Claude && email is not null && matching.Any(a => a["folder"] is null && a["email"] is null &&
            Json.Str(a, "name")?.Contains('@') != true))
            throw CommandFailure.Invalid("Add this profile in Settings › Accounts to choose how to match it to an existing sign-in.");
        var id = makeId();
        Unique(State.Accounts, id, "account");
        var profile = Profile(added with { Id = id, Name = explicitName ?? added.Name }, home, email);
        State.Accounts.Add((JsonNode)profile);
        Additions.Add(id, path);
        Record("accounts." + Json.Id(id), null, Obj(("name", PrivateAccount(profile)), ("folder", profile["folder"]), ("provider", ProviderName(provider.Stored()))));
    }

    public void Keys(CommandArguments args)
    {
        var resolved = args.Words.Take(args.Action == "set" ? args.Words.Length : 1).Select(token => CommandEngine.Key(token, State)).ToArray();
        if (resolved.Select(Ref).Distinct().Count() != resolved.Length) throw CommandFailure.Usage("Give each key once.");
        foreach (var item in resolved)
        {
            string key = "keys." + Ref(item);
            bool router = IsRouter(item);
            switch (args.Action)
            {
                case "rename":
                    if (!router) throw CommandFailure.Invalid("Only OpenRouter keys can be renamed.");
                    Rename(item, key, args.Has("clear") ? null : Name(args.Words[1]), a => PrivateName(Json.Str(a, "name")));
                    break;
                case "move":
                    if (!router) throw CommandFailure.Invalid("Only OpenRouter keys can be moved.");
                    var ordered = State.Keys.OfType<JsonObject>().Where(IsRouter).ToList();
                    int from = ordered.IndexOf(item);
                    int to = Position(args, from, ordered.Count, token =>
                    {
                        int offset = ordered.IndexOf(CommandEngine.Key(token, State));
                        return offset >= 0 ? offset : throw CommandFailure.Invalid("Move relative to an OpenRouter key.");
                    });
                    var indices = ordered.Select(State.Keys.IndexOf).ToArray();
                    ordered.RemoveAt(from);
                    ordered.Insert(to, item);
                    for (int i = 0; i < indices.Length; i++) State.Keys[indices[i]] = Copy(ordered[i]);
                    Record(key + ".position", from + 1, to + 1);
                    break;
                case "set":
                    SetPlacement(args, item, key, router);
                    SetFlag(args, item, key, "counted", "counted", Protection.Off);
                    break;
            }
        }
    }

    private static bool IsRouter(JsonObject item) => Ref(item).StartsWith("or:", StringComparison.Ordinal);

    private void Rename(JsonObject item, string key, string? name, Func<JsonObject, string?> shown)
    {
        if (Json.Str(item, "name") == name) return;
        string? old = shown(item);
        Optional(item, "name", name);
        differences.Add(new(key + ".name", old, shown(item), false));
    }

    private void SetPlacement(CommandArguments args, JsonObject item, string key, bool canShowOnIcon = true)
    {
        if (args["show-in"] is not { } raw) return;
        string placement = Placement(raw);
        if (!canShowOnIcon && placement == "menuBar") throw CommandFailure.Invalid("Anthropic keys cannot show on the icon.");
        Record(key + ".showIn", ShowIn(Json.Str(item, "placement")), ShowIn(placement));
        item["placement"] = placement;
    }

    private void SetFlag(CommandArguments args, JsonObject item, string key, string option, string field, Protection protection)
    {
        if (args[option] is not { } raw) return;
        bool on = On(raw, option);
        Record(key + "." + field, item[field], on, protection);
        item[field] = on;
    }

    private static int Position(CommandArguments args, int from, int count, Func<string, int> lookup)
    {
        if (args.Has("first")) return 0;
        if (args.Has("last")) return count - 1;
        if (args["to"] is { } raw)
        {
            if (int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int to) && to >= 1 && to <= count) return to - 1;
            throw CommandFailure.Invalid($"Choose a position from 1 to {count}.");
        }
        bool after = args.Has("after");
        int target = lookup(args[after ? "after" : "before"]!);
        return target == from ? from : target - (from < target ? 1 : 0) + (after ? 1 : 0);
    }

    private static void Move(JsonArray rows, int from, int to)
    {
        var item = rows[from];
        rows.RemoveAt(from);
        rows.Insert(to, item);
    }

    private static void Unique(JsonArray rows, Guid id, string noun)
    {
        if (rows.Any(row => Json.Id(Json.At(row, "id")) == id)) throw CommandFailure.Failed($"Could not assign a new {noun} ID.");
    }

    private static string Name(string raw) => Clean(raw).Trim() is { Length: > 0 } value ? value : throw CommandFailure.Invalid("Enter a name.");
    private static bool On(string raw, string option) => Switch(raw) ?? throw CommandFailure.Invalid($"Use on or off for --{option}.");
}
