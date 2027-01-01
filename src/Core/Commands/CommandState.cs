using System.Text;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;

namespace AgentsMonitor;

/// <summary>The redacted command snapshot. Its schema is shared with the Mac app.</summary>
internal sealed class CommandState(JsonObject document)
{
    public const int Version = 1;
    public JsonObject Document { get; } = document;
    public JsonObject Settings => (JsonObject)Document["settings"]!;
    public JsonArray Accounts => (JsonArray)Document["accounts"]!;
    public JsonArray Keys => (JsonArray)Document["keys"]!;
    public JsonArray Totals => (JsonArray)Document["totals"]!;
    public JsonArray Rules => (JsonArray)Document["rules"]!;
    public DateTimeOffset? LastAt => Epoch(Document["lastAt"]);
    public bool Refreshing => Json.Bool(Document, "refreshing") == true;
    public IEnumerable<JsonObject> Profiles => Accounts.OfType<JsonObject>();

    public static CommandState Create(string version, DateTimeOffset now) => new(Obj(
        ("v", Version), ("version", version), ("savedAt", Json.Epoch(now)), ("refreshing", false),
        ("accounts", new JsonArray()), ("settings", new JsonObject()), ("keys", new JsonArray()),
        ("totals", new JsonArray()), ("rules", new JsonArray()), ("managementKeySet", false),
        ("sources", Obj(("openRouter", "off"), ("anthropic", "off")))));

    public static CommandState? Decode(byte[] bytes) => Json.Parse(bytes) is JsonObject data &&
        StoredJson.WholeInt(data["v"]) == Version && Json.Str(data, "version") is not null && Epoch(data["savedAt"]) is not null &&
        StoredJson.Boolean(data["refreshing"]) is not null && StoredJson.Boolean(data["managementKeySet"]) is not null &&
        data["settings"] is JsonObject && data["sources"] is JsonObject sources &&
        IsSource(Json.Str(sources, "openRouter")) && IsSource(Json.Str(sources, "anthropic")) &&
        data["accounts"] is JsonArray accounts && accounts.All(ValidProfile) &&
        data["keys"] is JsonArray keys && keys.All(ValidKey) &&
        data["totals"] is JsonArray totals && totals.All(row => Json.Id(Json.At(row, "id")) is not null && SpendGroup.Read(row) is not null) &&
        data["rules"] is JsonArray rules && rules.All(row => Json.Id(Json.At(row, "id")) is not null && SpendRule.Read(row) is not null)
        ? new(data) : null;

    private static bool IsSource(string? source) => source is "off" or "waiting" or "ok" or "stale";

    private static bool ValidProfile(JsonNode? node) => node is JsonObject profile &&
        Json.Id(profile["id"]) is not null && Json.Str(profile, "name") is not null &&
        Providers.Parse(Json.Str(profile, "provider")) is not null && Placements.Parse(Json.Str(profile, "placement")) is not null &&
        StoredJson.Boolean(profile["desktopAlerts"]) is not null && StoredJson.Boolean(profile["ntfyAlerts"]) is not null &&
        Json.Str(profile, "state") is ("ok" or "stale" or "waiting" or "signed-out" or "refused" or "needs-sign-in" or "paused" or "failed") &&
        (profile["numbers"] is null || profile["numbers"] is JsonObject numbers && Epoch(numbers["at"]) is not null &&
            numbers["limits"] is JsonArray && numbers["limitResets"] is JsonArray && numbers["notes"] is JsonArray &&
            StoredJson.Boolean(numbers["workspaceBlocked"]) is not null);

    private static bool ValidKey(JsonNode? node) => node is JsonObject key && KeyRef.Parse(Json.Str(key, "ref")) is not null &&
        Placements.Parse(Json.Str(key, "placement")) is not null && StoredJson.Boolean(key["counted"]) is not null &&
        StoredJson.Boolean(key["stale"]) is not null;

    public byte[] Encode() => Encoding.UTF8.GetBytes(Write(Document) + "\n");
    public CommandState Clone() => new((JsonObject)Document.DeepClone());

    public bool Matches(CommandState other) => JsonNode.DeepEquals(Basis(), other.Basis());

    private JsonObject Basis()
    {
        // Poll readings can change during a command. Account status and configuration still count.
        var state = Clone();
        foreach (var field in new[] { "savedAt", "lastAt", "refreshing", "balance", "sources" })
            state.Document.Remove(field);
        foreach (var profile in state.Profiles)
        {
            if (!NeedsUser(profile)) profile.Remove("state");
            foreach (var field in new[] { "numbers", "retryAt", "error" })
                profile.Remove(field);
        }
        foreach (var key in state.Keys.OfType<JsonObject>())
            foreach (var field in new[] { "today", "week", "month", "stale", "error" })
                key.Remove(field);
        return state.Document;
    }

    public static string? DisplayPath(string? path, string home)
    {
        if (path is null) return null;
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(home)) return "(outside the home folder)";
        string root, full;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return "(outside the home folder)";
        }
        if (full.Equals(root, CommandPlace.Comparison)) return "~";
        if (!CommandPlace.Under(full, root)) return "(outside the home folder)";
        var relative = Clean(Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/'));
        return relative.Contains('@') ? "(folder hidden)" : "~/" + relative;
    }

    public static string PrivateAccount(JsonObject account) =>
        PrivateAccount(Json.Str(account, "name") ?? "", ProviderLabel(account), Id(account));

    internal static string PrivateAccount(string name, Provider? provider, Guid id) =>
        PrivateAccount(name, provider?.DisplayName() ?? "Account", Json.Id(id));

    private static string PrivateAccount(string name, string provider, string id) =>
        name.Contains('@') ? $"{provider} {id[..8]}" : name;

    public static bool NeedsUser(JsonObject profile) => Json.Str(profile, "state") is "signed-out" or "refused" or "needs-sign-in";

    public static string Id(JsonObject obj) => Json.Str(obj, "id") ?? "";
    public static string ProviderLabel(JsonObject account) =>
        Providers.Parse(Json.Str(account, "provider"))?.DisplayName() ?? "";
    public static string Ref(JsonObject key) => Json.Str(key, "ref") ?? "";

    public static JsonObject Profile(Account account, string home, string? email = null)
    {
        var profile = Obj(("id", Json.Id(account.Id)), ("name", Clean(account.Name)), ("provider", account.Provider.Stored()),
            ("placement", account.Placement.Stored()), ("desktopAlerts", account.DesktopAlerts),
            ("ntfyAlerts", account.NtfyEnabled), ("ownNtfyTopic", !string.IsNullOrWhiteSpace(account.NtfyTopicOverride)), ("state", "waiting"));
        Optional(profile, "email", (email ?? account.LoginEmail) is { } mail ? Clean(mail) : null);
        Optional(profile, "folder", DisplayPath(account.LocalPath, home));
        return profile;
    }

    public static void Optional(JsonObject obj, string key, JsonNode? value)
    {
        if (value is null) obj.Remove(key);
        else obj[key] = Copy(value);
    }

    public static JsonObject Limit(LimitInfo limit, Func<string?, string?> scrub)
    {
        string kind = limit.Kind switch
        {
            "session" or "five_hour" => "session",
            "week" or "weekly_all" or "seven_day" => "week",
            "month" or "monthly" => "month",
            "week-model" or "weekly_scoped" => "week-model",
            "session-model" or "session_scoped" => "session-model",
            "month-model" or "monthly_scoped" => "month-model",
            "code-review" or "code_review" => "code-review", _ => "other"
        };
        var row = Obj(("kind", kind), ("used", Math.Clamp(limit.Percent, 0, 100)), ("level", Names.Of(limit.Severity)),
            ("windowSeconds", Math.Max(0, limit.WindowLength.TotalSeconds)));
        Optional(row, "resetsAt", limit.ResetsAt is { } reset ? Json.Epoch(reset) : null);
        Optional(row, "model", scrub(limit.Model));
        if (kind == "other") Optional(row, "rawKind", scrub(limit.Kind));
        return row;
    }
}
