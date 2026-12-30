using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;

namespace AgentsMonitor;

internal static class CommandSettings
{
    // Protect what makes the app quieter and what makes it send or install.
    internal enum Protection { No, Yes, Off, On }

    internal static bool Protects(Protection protection, JsonNode? old, JsonNode? next) => !JsonNode.DeepEquals(old, next) && protection switch
    {
        Protection.Yes => true,
        Protection.Off => StoredJson.Boolean(next) == false,
        Protection.On => StoredJson.Boolean(next) == true,
        _ => false
    };

    internal sealed record Entry(string Key, string Type, JsonNode? Allowed, string Help, Protection Guard,
        JsonNode? Default, string? Covers = null, Func<Settings, JsonNode?>? Read = null,
        Func<Settings, JsonNode?, Settings>? Write = null, bool Switch = false)
    {
        public bool Available(CommandState state) => !Switch || state.Settings[Key] is not null;
        public JsonNode? Value(CommandState state) => state.Settings.TryGetPropertyValue(Key, out var value) ? value : Default;

        public JsonNode? Parse(string text, CommandState state)
        {
            JsonNode? raw;
            try { raw = JsonNode.Parse(text); }
            catch (System.Text.Json.JsonException) { raw = JsonValue.Create(text); }
            var word = Json.Str(raw);
            JsonNode? answer = (Type, Allowed) switch
            {
                ("switch", _) => JsonValue.Create(StoredJson.Boolean(raw) ?? (word is null ? null : CommandValue.Switch(word))),
                ("text", _) when word is not null && Origin(word) == word => raw,
                (_, JsonArray choices) => choices.FirstOrDefault(choice => word is not null && Json.Str(choice) is { } option
                    ? AccountFile.AsciiFold(word) == AccountFile.AsciiFold(option) : JsonNode.DeepEquals(raw, choice)),
                ("number", JsonObject range) when StoredJson.WholeInt(raw) is { } n &&
                    n >= Json.Int(range, "min") && n <= Json.Int(range, "max") => JsonValue.Create(n),
                ("choice", _) when word is not null => JsonValue.Create(AccountFile.AsciiFold(word) is "room" or "worst" or "local"
                    ? AccountFile.AsciiFold(word) : CommandState.Id(CommandEngine.Account(word, state))),
                _ => null
            };
            return answer ?? throw CommandFailure.Invalid($"Invalid value for {Key}. Allowed: {Text(Allowed)}.");
        }
    }

    private static readonly JsonArray Toggle = new(true, false);
    private static readonly Settings Defaults = new();
    private static JsonArray Choices<T>() where T : struct, Enum => Arr(Enum.GetValues<T>(), v => Names.Of(v));
    private static JsonObject Range(int min, int max) => Obj(("min", min), ("max", max));
    private static JsonArray Placements() => new("icon", "panel", "more", "hidden");

    public static readonly IReadOnlyList<Entry> Entries =
    [
        App("openAtLogin", "Start Agents Monitor at sign-in."),
        App("updateChecks", "Check for updates.", Protection.Off, true),
        App("updateInstall", "Install updates automatically.", Protection.On),
        App("usageData", "Share anonymous usage data.", Protection.On, true),
        Portable("app.pollSeconds", "pollSeconds", new JsonArray(30, 60, 180, 300, 600), "Seconds between usage checks."),
        Portable("app.providerBadge", "providerBadge", Choices<ProviderBadgeStyle>(), "How provider badges appear."),
        Portable("app.providerColors", "providerColors", Toggle, "Use provider colors."),
        Portable("alerts.enabled", "alertsEnabled", Toggle, "Enable alerts.", Protection.Yes),
        Portable("alerts.warning", "warningAlerts", Toggle, "Enable warning alerts.", Protection.Yes),
        Portable("alerts.critical", "criticalAlerts", Toggle, "Enable critical alerts.", Protection.Yes),
        Portable("alerts.extraUsage", "extraUsageAlerts", Toggle, "Alert when paid extra usage starts moving.", Protection.Yes),
        Portable("alerts.popups", "toastEnabled", Toggle, "Show pop-up alerts.", Protection.Off),
        Portable("alerts.sound", "soundEnabled", Toggle, "Play alert sounds.", Protection.Off),
        Portable("alerts.warningPercent", "thresholds.warning", Range(1, 99), "Usage percentage for warnings.", Protection.Yes),
        Portable("alerts.criticalPercent", "thresholds.critical", Range(1, 100), "Usage percentage for critical alerts.", Protection.Yes),
        Portable("alerts.warningStyle", "alertStyles.warning", Styles(), "Warning pop-up style."),
        Portable("alerts.criticalStyle", "alertStyles.critical", Styles(), "Critical pop-up style."),
        Portable("alerts.groupOpen", "groupAlwaysExpanded", Toggle, "Automatically expand grouped alerts."),
        new("alerts.ntfyServer", "text", "An HTTP or HTTPS origin.", "Server used for ntfy alerts.", Protection.Yes,
            Defaults.NtfyServer, "Settings.NtfyServer", s => Origin(s.NtfyServer), (s, v) => s with { NtfyServer = Text(v) }),
        SecretEntry("alerts.ntfyTopic", "Settings › Alerts › ntfy", "Settings.NtfyDefaultTopic", s => !string.IsNullOrWhiteSpace(s.NtfyDefaultTopic)),
        SecretEntry("alerts.ntfyToken", "Settings › Alerts › ntfy"),
        SecretEntry("alerts.ntfyFallback", "Settings › Alerts › ntfy"),
        new("keys.balanceShowIn", "choice", Placements(), "Where to show the OpenRouter balance.", Protection.No,
            ShowIn(Defaults.OpenRouter.BalancePlacement.Stored()), "OpenRouterSettings.BalancePlacement",
            s => ShowIn(s.OpenRouter.BalancePlacement.Stored()),
            (s, v) => s with { OpenRouter = s.OpenRouter with { BalancePlacement = AgentsMonitor.Placements.Parse(Placement(Text(v)))!.Value } }),
        new("keys.newShowIn", "choice", Placements(), "Where a key that appears later shows.", Protection.No,
            ShowIn(Defaults.NewKeys.Placement.Stored()), "NewKeyDefaults.Placement", s => ShowIn(s.NewKeys.Placement.Stored()),
            (s, v) => s with { NewKeys = s.NewKeys with { Placement = AgentsMonitor.Placements.Parse(Placement(Text(v)))!.Value } }),
        Portable("keys.newCounted", "newKeys.counted", Toggle, "Count a key that appears later in the Total."),
        new("keys.desktopAlerts", "switch", Toggle, "Send desktop spend alerts.", Protection.Off, Defaults.OpenRouter.DesktopAlerts,
            "OpenRouterSettings.DesktopAlerts", s => s.OpenRouter.DesktopAlerts,
            (s, v) => s with { OpenRouter = s.OpenRouter with { DesktopAlerts = StoredJson.Boolean(v) == true } }),
        new("keys.ntfyAlerts", "switch", Toggle, "Send ntfy spend alerts.", Protection.Yes, Defaults.OpenRouter.NtfyEnabled,
            "OpenRouterSettings.NtfyEnabled", s => s.OpenRouter.NtfyEnabled,
            (s, v) => s with { OpenRouter = s.OpenRouter with { NtfyEnabled = StoredJson.Boolean(v) == true } }),
        SecretEntry("keys.ntfyTopic", "Settings › OpenRouter › Delivery", "OpenRouterSettings.NtfyTopicOverride", s => !string.IsNullOrWhiteSpace(s.OpenRouter.NtfyTopicOverride)),
        new("keys.anthropicPeriod", "choice", Choices<AnthropicPeriod>(), "Spend period for Anthropic API keys.", Protection.No, "last30Days"),
        SecretEntry("keys.openRouterConnected", "Settings › OpenRouter", "OpenRouterSettings.ManagementKeyConfigured"),
        SecretEntry("keys.anthropicConnected", "Settings › API Keys › Anthropic"),
        Portable("look.showExtraUsage", "menuBarShowSpend", Toggle, "Show extra usage spent on the icon."),
        new("commands.allowProtected", "switch", Toggle, "Allow commands to change protected settings.", Protection.Yes, false,
            "Settings.CommandsMayChangeProtected", s => s.CommandsMayChangeProtected),
        .. AccountFileSetting.Fields.Where(f => f.Group == "look").Select(f => Portable(f.Key, f.Key, LookAllowed(f),
            "Appearance: " + Regex.Replace(f.Name, "([A-Z])", " $1").ToLowerInvariant() + "."))
    ];

    private static JsonArray Styles() => Arr(AccountFileSetting.PortableStyleNames.Order(StringComparer.Ordinal), s => s);

    private static Entry App(string name, string help, Protection guard = Protection.No, bool on = false) =>
        new("app." + name, "switch", Toggle, help, guard, on, Switch: true);

    private static Entry SecretEntry(string key, string place, string? covers = null, Func<Settings, bool>? get = null) =>
        new(key, "secret", place, $"Set in {place}.", Protection.Yes, Secret(null), covers, get is null ? null : s => Secret(get(s)));

    private static Entry Portable(string key, string portable, JsonNode allowed, string help, Protection guard = Protection.No)
    {
        var field = AccountFileSetting.Fields.Single(f => f.Key == portable);
        JsonNode? Read(Settings settings)
        {
            string? raw = field.Get(settings);
            if (field.Group == "alertStyles") return field.Allows(raw ?? "") ? raw : "meter";
            if (key == "look.numberFollows") return Guid.TryParse(raw, out var id) ? Json.Id(id) : field.Allows(raw ?? "") ? raw : "room";
            if (raw is null) return null;
            return field.Type == AccountFileSetting.Kind.String ? JsonValue.Create(raw) : JsonNode.Parse(raw);
        }
        var cover = field.Group switch
        {
            "look" => "Look." + Upper(field.Name), "newKeys" => "NewKeyDefaults." + Upper(field.Name),
            "thresholds" => "AlertThresholds." + Upper(field.Name), _ => "Settings." + Upper(field.Group ?? field.Name)
        };
        string type = field.Type switch
        {
            AccountFileSetting.Kind.Integer => "number", AccountFileSetting.Kind.Boolean => "switch", _ => "choice"
        };
        return new(key, type, allowed, help, guard, Read(Defaults), cover, Read, (s, v) => field.Set(s, Text(v)));
    }

    private static string Upper(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private static JsonNode LookAllowed(AccountFileSetting field) => field.Name switch
    {
        "popoverWidth" => Range(420, 560), "cardGap" => Range(0, 14), "cardPadding" => Range(2, 14),
        "cardRadius" => Range(0, 16), "nameWidth" => Range(70, 150), "barThickness" => Range(2, 10),
        "percentSize" => Range(10, 15), "captionSize" => Range(9, 12), "warnFrom" => Range(50, 95),
        "blockedAt" => Range(90, 100), "markSize" => Range(5, 14), "markGap" => Range(1, 8),
        "order" => Choices<CardOrder>(), "barStyle" => Choices<BarStyle>(), "barColor" => Choices<BarColor>(),
        "resetPlacement" => Choices<ResetPlacement>(), "resetFormat" => Choices<ResetFormat>(),
        "resetPrefix" => Choices<ResetPrefix>(), "captionColor" => Choices<CaptionColor>(), "chevron" => Choices<ChevronMode>(),
        "markScope" => Choices<MarkScope>(), "markStyle" => Choices<MarkStyle>(), "markColor" => Choices<MarkColor>(),
        "markSource" or "numberSource" => Choices<LimitSource>(), "markBlocked" => Choices<BlockedMark>(),
        "markFollowed" => Choices<FollowedMark>(), "numberVisible" => Choices<NumberVisible>(),
        "numberFollows" => JsonValue.Create("room, worst, local or an account"),
        _ when field.Type == AccountFileSetting.Kind.Boolean => Toggle,
        _ => throw new InvalidOperationException($"Add the command choices for {field.Key}.")
    };

    public static string? Origin(string text)
    {
        if (!(text.StartsWith("http://", StringComparison.Ordinal) || text.StartsWith("https://", StringComparison.Ordinal)) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
        int start = text.IndexOf("://", StringComparison.Ordinal) + 3;
        int end = text.IndexOfAny(['/', '?', '#'], start);
        string authority = end < 0 ? text : text[..end];
        string host = authority[(Math.Max(start - 1, authority.LastIndexOf('@')) + 1)..];
        return host.Length == 0 || host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')
            ? null : text[..start] + host;
    }
}
