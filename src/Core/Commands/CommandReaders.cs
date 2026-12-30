using System.Globalization;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;
using static AgentsMonitor.CommandState;

namespace AgentsMonitor;

internal sealed partial class CommandReaders(CommandState state, CommandArguments args, IReadOnlyList<UsageSample> history,
    DateTimeOffset now, bool running)
{
    private record Availability(string? Why, int? Percent, DateTimeOffset? ResetsAt, DateTimeOffset? FreeAgainAt,
        long? Age, JsonObject[] Tightest);

    private int PollSeconds => I(state.Settings, "app.pollSeconds") ?? new Settings().PollSeconds;
    private bool Emails => args.Has("emails");
    private static string? S(JsonNode? row, string key) => Json.Str(row, key);
    private static int? I(JsonNode? row, string key) => StoredJson.WholeInt(Json.At(row, key));
    private static double? N(JsonNode? row, string key) => Json.NumberOnly(Json.At(row, key));
    private static bool B(JsonNode? row, string key) => Json.Bool(row, key) == true;
    private static DateTimeOffset? At(JsonNode? row, string key) => Epoch(Json.At(row, key));
    private static IEnumerable<JsonObject> Rows(JsonNode? row, string key) => Json.Arr(row, key)?.OfType<JsonObject>() ?? [];
    private static bool Blocks(JsonObject window) => S(window, "kind") is "session" or "week" or "month";
    private static bool NeedsUser(JsonObject account) => S(account, "state") is "signed-out" or "refused" or "needs-sign-in";
    private static string Login(JsonObject account) => account["folder"] is null ? "own" : "folder";
    private static bool Hidden(JsonObject account) => S(account, "name")?.Contains('@') == true;
    private string Name(JsonObject account) => Emails ? S(account, "name") ?? "" : PrivateAccount(account);
    private string? Email(JsonObject account) => Emails ? S(account, "email") ?? (Hidden(account) ? S(account, "name") : null) : null;
    private bool On(string key) => StoredJson.Boolean(state.Settings[key]) ??
        StoredJson.Boolean(CommandSettings.Entries.Single(entry => entry.Key == key).Default) ?? false;
    private static string OnOff(bool value) => value ? "on" : "off";
    private string ClosedLine => $"Agents Monitor is closed. Saved {Duration(Seconds(Math.Max(0, (now - At(state.Document, "savedAt")!.Value).TotalSeconds)))} ago.";
    private CommandAnswer Answer(JsonNode? value, string text) => CommandEngine.Answer(args, value, text);

    private Availability RoomFor(JsonObject account, int minimum = 0, bool requireRunning = true)
    {
        var numbers = account["numbers"];
        var windows = Rows(numbers, "limits").Where(Blocks).ToArray();
        int? highest = windows.Select(w => I(w, "used")).Max();
        int? percent = 100 - highest;
        var tightest = windows.Where(w => I(w, "used") == highest).ToArray();
        double? age = N(numbers, "at") is { } time ? Json.Epoch(now) - time : null;
        string? status = S(account, "state");
        string? why = (requireRunning && !running, status) switch
        {
            (true, _) => "closed-app", (_, "stale") => "old-numbers", (_, not "ok") => status,
            _ when age < 0 || age > Math.Max(600, (double)PollSeconds * 2) => "old-numbers",
            _ when B(numbers, "workspaceBlocked") => "workspace-limit",
            _ when highest is null => "no-window", _ when highest == 100 => "full",
            _ when percent < minimum => "below-minimum", _ => null
        };
        return new(why, percent, Latest(tightest), Latest(windows.Where(w => I(w, "used") == 100)),
            age is { } seconds ? Seconds(seconds) : null, tightest);
    }

    private static DateTimeOffset? Latest(IEnumerable<JsonObject> limits)
    {
        var dates = limits.Select(w => At(w, "resetsAt")).ToArray();
        return dates.Contains(null) ? null : dates.Max();
    }

    private (JsonObject Account, Availability Room)[] ByRoom(IEnumerable<JsonObject> accounts, int minimum = 0) =>
        accounts.Select(a => (Account: a, Room: RoomFor(a, minimum))).OrderByDescending(row => row.Room.Percent ?? -1).ToArray();

    public CommandAnswer Status()
    {
        var rooms = ByRoom(state.Profiles);
        var usable = rooms.Where(row => row.Room.Why is null).ToArray();
        int full = state.Profiles.Count(a => RoomFor(a, requireRunning: false).Why is "full" or "workspace-limit");
        int signIn = state.Profiles.Count(NeedsUser);
        var best = usable.Length == 0 ? null : Obj(("id", Id(usable[0].Account)), ("name", PrivateAccount(usable[0].Account)), ("roomPercent", usable[0].Room.Percent));
        var result = Obj(("running", running), ("version", state.Document["version"]), ("savedAt", Date(At(state.Document, "savedAt"))),
            ("polling", Obj(("everySeconds", PollSeconds), ("lastAt", Date(state.LastAt)), ("refreshing", running && state.Refreshing))),
            ("accounts", Obj(("total", rooms.Length), ("usable", usable.Length), ("full", full),
                ("needSignIn", signIn), ("unknown", rooms.Length - usable.Length - full - signIn))),
            ("best", best), ("alerts", On("alerts.enabled")), ("allowProtected", On("commands.allowProtected")));
        var heading = running ? $"Agents Monitor is running. {usable.Length} of {rooms.Length} accounts have room." : ClosedLine;
        return Answer(result, CommandText.Join(state.Profiles.Select(a => $"{PrivateAccount(a)}: {RoomLine(RoomFor(a))}").Prepend(heading)));
    }

    public CommandAnswer Room()
    {
        int minimum = 0;
        if (args["min"] is { } raw && (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out minimum) || minimum is < 0 or > 100))
            throw CommandFailure.Invalid("--min must be from 0 to 100.");
        var selected = state.Profiles;
        if (args["provider"] is { } option)
        {
            string provider = ParseProvider(option) ?? throw CommandFailure.Invalid("Choose claude, openai or gemini.");
            selected = selected.Where(a => S(a, "provider") == provider);
        }
        var rows = ByRoom(selected, minimum);
        var usable = rows.Where(row => row.Room.Why is null).ToArray();
        var other = rows.Where(row => row.Room.Why is not null).ToArray();
        var lines = new List<string> { !running ? ClosedLine : usable.Length == 0 ? "No accounts have usable room." : $"Accounts with room: {usable.Length}." };
        JsonObject Row((JsonObject Account, Availability Room) pair)
        {
            var (account, room) = pair;
            var details = new List<string> { RoomLine(room) };
            var row = Obj(("id", Id(account)), ("name", Name(account)), ("provider", ProviderName(S(account, "provider"))),
                ("email", Email(account)), ("roomPercent", room.Percent), ("ageSeconds", room.Age));
            if (room.Why is null)
            {
                var fullAt = room.Tightest.Select(limit => FullAt(limit, Samples(account))).Min();
                row["folder"] = Copy(account["folder"]);
                row["login"] = Login(account);
                row["resetsAt"] = Date(room.ResetsAt);
                row["fullAt"] = Date(fullAt);
                details.Add(S(account, "folder") ?? "own login");
                if (room.ResetsAt is { } reset) details.Add("resets " + Relative(reset));
                if (fullAt is { } full) details.Add("full " + Relative(full) + " at this pace");
            }
            else
            {
                row["why"] = room.Why;
                row["freeAgainAt"] = Date(room.FreeAgainAt);
                if (room.FreeAgainAt is { } free) details.Add("full windows reset " + Relative(free));
            }
            if (room.Age is { } age) details.Add(AgeLabel(age));
            lines.Add(Name(account) + ": " + string.Join(" · ", details));
            return row;
        }
        var result = Obj(("usable", Arr(usable, Row)), ("other", Arr(other, Row)));
        return Answer(result, CommandText.Join(lines));
    }

    public CommandAnswer Accounts()
    {
        bool show = args.Action == "show";
        var accounts = show ? [CommandEngine.Account(args.Words[0], state)] : state.Profiles.ToArray();
        var text = new CommandText();
        if (!running) text.Lines.Add(ClosedLine);
        if (accounts.Length == 0) text.Lines.Add("No accounts.");
        var rows = Arr(accounts, account =>
        {
            var room = RoomFor(account);
            int position = state.Accounts.IndexOf(account) + 1;
            var placement = ShowIn(S(account, "placement"));
            var age = room.Age is { } seconds ? " · " + AgeLabel(seconds) : "";
            text.Lines.Add($"{position}. {Name(account)} [{Id(account)}] · {ProviderLabel(account)} · {placement} · {RoomLine(room)}{age}");
            if (S(account, "folder") is { } folder) text.Lines.Add("  Folder: " + folder);
            var action = Action(account);
            if (action is not null) text.Lines.Add("  " + action);
            JsonNode? numbers = null;
            if (account["numbers"] is JsonObject snapshot)
                numbers = Numbers(snapshot, room.Age, Samples(account), text);
            text.Outside(S(account, "error"));
            return Obj(("id", Id(account)), ("name", Name(account)), ("nameHidden", Hidden(account) && !Emails), ("email", Email(account)),
                ("provider", ProviderName(S(account, "provider"))), ("login", Login(account)), ("folder", account["folder"]),
                ("position", position), ("showIn", placement), ("desktopAlerts", account["desktopAlerts"]), ("ntfyAlerts", account["ntfyAlerts"]),
                ("ownNtfyTopic", Secret(Json.Bool(account, "ownNtfyTopic"))), ("state", account["state"]), ("retryAt", Date(At(account, "retryAt"))),
                ("action", action), ("usable", room.Why is null), ("why", room.Why), ("roomPercent", room.Percent),
                ("freeAgainAt", Date(room.FreeAgainAt)), ("numbers", numbers), ("untrusted", Obj(("error", account["error"]))));
        });
        return Answer(show ? rows[0] : rows, text.Output);
    }

    private JsonObject Numbers(JsonObject snapshot, long? age, UsageSample[] samples, CommandText text)
    {
        var limits = Arr(Rows(snapshot, "limits"), limit =>
        {
            var reset = At(limit, "resetsAt");
            double seconds = N(limit, "windowSeconds") ?? 0;
            int used = I(limit, "used") ?? 0;
            text.Lines.Add($"  {Label(limit)}: {used}% used" + (reset is { } date ? " · resets " + Relative(date) : ""));
            text.Outside(S(limit, "model"));
            text.Outside(S(limit, "rawKind"));
            var pace = reset is { } until ? Pace.Fraction(until, TimeSpan.FromSeconds(seconds), now) : null;
            return Obj(("kind", limit["kind"]), ("label", Label(limit)), ("usedPercent", used), ("leftPercent", 100 - used),
                ("resetsAt", Date(reset)), ("windowSeconds", Money(seconds)), ("blocks", Blocks(limit)), ("level", limit["level"]),
                ("evenPercent", pace is { } p ? Math.Round(p * 100, MidpointRounding.AwayFromZero) : null),
                ("fullAt", Date(FullAt(limit, samples))), ("untrusted", UntrustedLimit(limit)));
        });
        JsonNode? extra = null;
        if (snapshot["extraUsage"] is JsonObject spend)
        {
            bool on = B(spend, "on");
            text.Lines.Add(("  Extra usage: " + (on ? Text(Money(N(spend, "used"))) : "off") + " " + (on ? S(spend, "currency") : "")).TrimEnd());
            extra = Obj(("on", on), ("used", Money(N(spend, "used"))), ("limit", Money(N(spend, "limit"))),
                ("currency", spend["currency"]), ("percent", spend["percent"]), ("outOfCredits", spend["outOfCredits"]));
        }
        text.Outside(S(snapshot, "plan"));
        if (snapshot["notes"] is JsonArray notes)
            foreach (var note in notes) text.Outside(Json.Str(note));
        return Obj(("at", Date(At(snapshot, "at"))), ("ageSeconds", age), ("limits", limits), ("extraUsage", extra),
            ("limitResets", Arr(Rows(snapshot, "limitResets"), r => Obj(("left", r["left"]), ("expiresAt", Date(At(r, "expiresAt"))),
                ("usableNow", r["usableNow"])))), ("untrusted", Obj(("plan", snapshot["plan"]), ("notes", snapshot["notes"]))));
    }

    private string? Action(JsonObject account) => S(account, "state") switch
    {
        "signed-out" or "needs-sign-in" => Login(account) == "own" ? "Sign in again in Settings › Accounts." : $"Sign in to {ProviderLabel(account)} for this profile.",
        "refused" => "Allow access to this sign-in in the app.",
        "paused" when At(account, "retryAt") is { } retry => $"The next check can run {Relative(retry)}.",
        _ => null
    };

    public CommandAnswer Alerts()
    {
        int warning = I(state.Settings, "alerts.warningPercent") ?? new Settings().Thresholds.Warning;
        int critical = I(state.Settings, "alerts.criticalPercent") ?? new Settings().Thresholds.Critical;
        var limits = new JsonArray();
        var user = new JsonArray();
        var text = new CommandText();
        if (!running) text.Lines.Add(ClosedLine);
        text.Lines.Add($"Alerts are {OnOff(On("alerts.enabled"))}. Warning at {warning}%, critical at {critical}%.");
        var accounts = Arr(state.Profiles, account =>
        {
            string id = Id(account), name = PrivateAccount(account);
            if (NeedsUser(account))
            {
                string? next = Action(account);
                user.Add((JsonNode)Obj(("id", id), ("name", name), ("state", account["state"]), ("action", next)));
                text.Lines.Add($"{name}: {next ?? "Open Settings › Accounts."}");
            }
            var current = S(account, "state") == "ok" ? account["numbers"] : null;
            var windows = Rows(current, "limits").ToList();
            if (Json.At(current, "extraUsage") is JsonObject spend && B(spend, "on") && spend["limit"] is not null)
                windows.Add(Obj(("kind", "other"), ("rawKind", "spend"), ("level", "normal"), ("used", spend["percent"])));
            foreach (var limit in windows)
            {
                int used = I(limit, "used") ?? 0;
                string? level = S(account, "provider") == "claude" ? S(limit, "level") : null;
                if (used < warning && level is not ("warning" or "critical")) continue;
                level = used >= critical || level == "critical" ? "critical" : "warning";
                bool isSpend = S(limit, "rawKind") == "spend";
                string label = isSpend ? "Extra usage" : Label(limit);
                limits.Add((JsonNode)Obj(("id", id), ("name", name), ("kind", limit["kind"]), ("label", label), ("level", level),
                    ("usedPercent", used), ("untrusted", UntrustedLimit(limit))));
                text.Lines.Add($"{name}: {label} at {used}% ({level}).");
                text.Outside(S(limit, "model"));
                if (!isSpend) text.Outside(S(limit, "rawKind"));
            }
            var desktop = B(account, "desktopAlerts");
            var ntfy = B(account, "ntfyAlerts") && (B(account, "ownNtfyTopic") || B(state.Settings["alerts.ntfyTopic"], "set"));
            text.Lines.Add($"{name}: desktop {OnOff(desktop)}, ntfy {OnOff(ntfy)}.");
            return Obj(("id", id), ("desktop", desktop), ("ntfy", ntfy));
        });
        var channels = new JsonObject();
        foreach (var key in new[] { "alerts.enabled", "alerts.warning", "alerts.critical", "alerts.extraUsage",
            "alerts.popups", "alerts.sound", "keys.desktopAlerts", "keys.ntfyAlerts" })
        {
            channels[key] = On(key);
            text.Lines.Add($"{key} = {Text(channels[key])}");
        }
        return Answer(Obj(("channels", channels), ("accounts", accounts), ("limits", limits),
            ("needUser", user), ("warningPercent", warning), ("criticalPercent", critical)), text.Output);
    }

    private UsageSample[] Samples(JsonObject account) =>
        history.Where(sample => Json.Id(sample.Id) == Id(account) && double.IsFinite(sample.T)).OrderBy(sample => sample.T).ToArray();

    private static JsonObject UntrustedLimit(JsonObject limit) => Obj(("model", limit["model"]), ("kind", limit["rawKind"]));
    private static string Label(JsonObject limit) => S(limit, "kind") switch
    {
        "session" => N(limit, "windowSeconds") == 18000 ? "5 hours" : "Session",
        "week" => "Week", "month" => "Month", "week-model" => "Week per model",
        "session-model" => "Session per model", "month-model" => "Month per model", "code-review" => "Code review", _ => "Other"
    };

    private DateTimeOffset? FullAt(JsonObject row, UsageSample[] samples)
    {
        string kind = S(row, "kind") switch
        {
            "week" => "weekly_all", "month" => "monthly", "week-model" => "weekly_scoped",
            "session-model" => "session_scoped", "month-model" => "monthly_scoped", "code-review" => "code_review",
            _ => S(row, "rawKind") ?? S(row, "kind") ?? ""
        };
        var limit = new LimitInfo(kind, I(row, "used") ?? 0, Names.Parse<Severity>(S(row, "level")) ?? Severity.Normal,
            At(row, "resetsAt"), S(row, "model"), window: TimeSpan.FromSeconds(N(row, "windowSeconds") ?? 0));
        return Burn.ProjectedFull(samples.Where(s => s.Percents.ContainsKey(limit.Label))
            .Select(s => (s.Date, Math.Clamp(s.Percents[limit.Label], 0, 100))), limit, now);
    }

    private static string RoomLine(Availability room) => room.Percent is { } percent
        ? $"{percent}% room" + (room.Why is { } why ? $" ({why})" : "") : room.Why ?? "unknown";
    private string Relative(DateTimeOffset date) => (date - now).TotalSeconds is var span && span > 0
        ? "in " + Duration(Seconds(span)) : Duration(Seconds(-span)) + " ago";
    private static string AgeLabel(long seconds) => seconds < 0 ? $"timestamp {Duration(-seconds)} ahead" : $"{Duration(seconds)} old";
    private static long Seconds(double seconds) => (long)seconds;
    private static string Duration(long seconds)
    {
        long days = seconds / 86400, hours = seconds / 3600 % 24, minutes = seconds / 60 % 60;
        if (days > 0) return $"{days} d" + (hours > 0 ? $" {hours} h" : "");
        if (hours > 0) return $"{hours} h" + (minutes > 0 ? $" {minutes} min" : "");
        return minutes > 0 ? $"{minutes} min" : $"{seconds} s";
    }
}
