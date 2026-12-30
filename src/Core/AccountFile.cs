using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentsMonitor;

public enum AccountFileError
{
    Unreadable, TooLarge, NotOurs, OtherApp, NewerFormat, Format, Damaged,
    Name, Folder, Account, Setting, DuplicateName, DuplicateFolder, DuplicateGemini, TooManyAccounts,
    Stale, Busy, Write, Save, Backup, NoUndo,
}

public sealed class AccountFileException(AccountFileError error) : Exception(error switch
{
    AccountFileError.Unreadable => "Couldn't read the file. Choose it again.",
    AccountFileError.TooLarge => "The file is over 1 MB. Export a smaller list.",
    AccountFileError.NotOurs => "This isn't an Agents Monitor account file. Choose one exported by Agents Monitor.",
    AccountFileError.OtherApp => "This is an AgentsSessionHopper profile file. Open it in AgentsSessionHopper.",
    AccountFileError.NewerFormat => "This file was made by a newer version of Agents Monitor. Update this app first.",
    AccountFileError.Format => "This file uses an unsupported format. Export it again.",
    AccountFileError.Damaged => "The file was changed or damaged after the export. Export it again.",
    AccountFileError.Name => "An account name can't be shared. Export the list again.",
    AccountFileError.Folder => "An account folder can't be shared. Export the list again.",
    AccountFileError.Account => "The file has an unsupported account type. Export it again.",
    AccountFileError.Setting => "A setting is outside the supported choices or range. Check the settings and export again.",
    AccountFileError.DuplicateName => "Two accounts have the same name. Give them different names and export again.",
    AccountFileError.DuplicateFolder => "Two accounts use the same folder. Check the account list and export again.",
    AccountFileError.DuplicateGemini => "Only one Gemini account can be imported. Check the account list and export again.",
    AccountFileError.TooManyAccounts => "The file has more than 100 accounts. Export a smaller list.",
    AccountFileError.Stale => "The settings or folders have changed since the preview. Look again.",
    AccountFileError.Busy => "An account import or undo is in progress. Try again when it finishes.",
    AccountFileError.Write => "Couldn't write the account file. Choose where to save it again.",
    AccountFileError.Save => "Couldn't save the account list and settings. The account list and settings stayed as they were.",
    AccountFileError.Backup => "Couldn't use the import backup. Check access to the app's data folder.",
    AccountFileError.NoUndo => "There is no account import to undo.",
    _ => throw new ArgumentOutOfRangeException(nameof(error)),
})
{
    public AccountFileError Error { get; } = error;
}

/// <summary>An account list that passed both the file check and the value checks.</summary>
public sealed class AccountFile
{
    public const string Filename = "Agents Monitor accounts.json";
    public const int MaxBytes = 1_048_576;
    public const int MaxAccounts = 100;
    private const string App = "AgentsMonitor";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] AccountKeys = ["name", "provider", "folder", "ownLogin", "placement", "desktopAlerts"];
    private static readonly string[] SettingsKeys = ["pollSeconds", "thresholds", "menuBarShowSpend", "look", "toastEnabled",
        "soundEnabled", "extraUsageAlerts", "alertsEnabled", "warningAlerts", "criticalAlerts", "providerBadge", "providerColors",
        "newKeys", "alertStyles", "groupAlwaysExpanded"];

    public sealed record Exported(string Text, Seq<string> Included, Seq<string> LeftOut)
    {
        public Seq<string> NotInFile { get; } = ["Sign-ins and email addresses.", "ntfy settings.",
            "API keys, OpenRouter, Anthropic spend, totals and spend rules.", "History."];
        public string NameNotice => "The names and folders shown here are in the file as written.";
        public byte[] Bytes => Utf8.GetBytes(Text);

        public void Write(string path)
        {
            try { StateFile.WriteBytes(Path.GetFullPath(path), Bytes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new AccountFileException(AccountFileError.Write);
            }
        }
    }

    /// <summary>Only the folder and the files the app reads there are probed. No contents or logins are read.</summary>
    public enum FolderFact { Missing, Folder, Blocked }

    internal sealed record Entry(string? Name, Provider Provider, Placement Placement, bool DesktopAlerts,
        string? Folder = null, bool OwnLogin = false)
    {
        internal JsonObject Write()
        {
            var fields = new JsonObject
            {
                ["provider"] = Provider.Stored(), ["placement"] = Placement.Stored(), ["desktopAlerts"] = DesktopAlerts,
            };
            if (Name is not null) fields["name"] = Name;
            if (Folder is not null) fields["folder"] = Folder;
            if (OwnLogin) fields["ownLogin"] = true;
            return fields;
        }
    }

    private AccountFile(IReadOnlyList<Entry> accounts, IReadOnlyDictionary<string, string> settings) =>
        (Accounts, Settings) = (accounts, settings);

    internal IReadOnlyList<Entry> Accounts { get; }
    internal IReadOnlyDictionary<string, string> Settings { get; }

    public static Exported Export(IEnumerable<Account> accounts, Settings settings, string home,
        IReadOnlyDictionary<string, FolderFact>? folderFacts = null)
    {
        var entries = new List<JsonObject>();
        var included = new List<string>();
        var leftOut = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        var hasGemini = false;
        foreach (var account in accounts)
        {
            var provider = account.Provider;
            var name = SafeName(account.Name) ? account.Name : null;
            var label = name ?? provider.DisplayName();
            var entry = new Entry(name, provider, account.Placement, account.DesktopAlerts);
            switch (provider, account.Kind)
            {
                case (Provider.Claude, AccountKind.Remote):
                    entry = entry with { OwnLogin = true };
                    break;
                case (Provider.Claude or Provider.Codex, AccountKind.Local local):
                    var folder = PortableFolder(local.ConfigDirPath, provider, home);
                    if (folder is null || (folderFacts is null ? ProbeFolder(folder, home) :
                            folderFacts.GetValueOrDefault(folder, FolderFact.Blocked)) == FolderFact.Blocked)
                    {
                        leftOut.Add($"“{label}” uses a folder that can't be shared. Use a profile folder directly in your home folder.");
                        continue;
                    }
                    if (!folders.Add(AsciiFold(folder)))
                    {
                        leftOut.Add($"“{label}” uses a folder already in the file. Keep one account for that folder and export again.");
                        continue;
                    }
                    entry = entry with { Folder = folder };
                    break;
                case (Provider.Gemini, _):
                    if (hasGemini)
                    {
                        leftOut.Add("Only one Gemini account can be shared. Keep one Gemini account and export again.");
                        continue;
                    }
                    hasGemini = true;
                    break;
                case (Provider.Codex, AccountKind.Remote):
                    leftOut.Add($"“{label}” has no Codex folder. Add it from its profile folder and export again.");
                    continue;
                default:
                    continue;
            }

            if (name is null)
                leftOut.Add($"A {provider.DisplayName()} name was left out because it can't be shared. It gets a new name when imported.");
            else if (!names.Add(AsciiFold(name)))
            {
                entry = entry with { Name = null };
                leftOut.Add($"A repeated {provider.DisplayName()} name was left out. It gets a new name when imported.");
            }
            entries.Add(entry.Write());
            var displayName = entry.Name ?? $"{provider.DisplayName()} (gets a new name)";
            included.Add(entry.Folder is { } sharedFolder ? $"{displayName} ({sharedFolder})" : displayName);
        }

        if (entries.Count > MaxAccounts) throw new AccountFileException(AccountFileError.TooManyAccounts);
        var fields = new JsonObject { ["alertStyles"] = new JsonObject() };
        foreach (var field in AccountFileSetting.Fields)
        {
            if (field.Get(settings) is not { } value) continue;
            if (field.Allows(value)) field.Insert(fields, value);
            else if (!field.Optional) throw new AccountFileException(AccountFileError.Setting);
        }
        if (settings.Thresholds.Warning >= settings.Thresholds.Critical) throw new AccountFileException(AccountFileError.Setting);
        var text = Canonical(entries, fields);
        if (text.Length > MaxBytes) throw new AccountFileException(AccountFileError.TooLarge);
        return new(text, included.ToSeq(), leftOut.ToSeq());
    }

    public static AccountFile Read(string path)
    {
        byte[] bytes;
        try
        {
            // A short read also bounds a file that grows after it is opened.
            path = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows() && WindowsDevice(path) ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new AccountFileException(AccountFileError.Unreadable);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!stream.CanSeek) throw new AccountFileException(AccountFileError.Unreadable);
            if (stream.Length > MaxBytes) throw new AccountFileException(AccountFileError.TooLarge);
            using var reader = new BinaryReader(stream);
            bytes = reader.ReadBytes(MaxBytes + 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AccountFileException(AccountFileError.Unreadable);
        }
        return Read(bytes);
    }

    private static bool WindowsDevice(string path)
    {
        var unc = OrdinaryUnc(path);
        return unc.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            unc.StartsWith(@"\\?\GLOBALROOT\", StringComparison.OrdinalIgnoreCase) ||
            unc.StartsWith(@"\\?\pipe\", StringComparison.OrdinalIgnoreCase) ||
            unc.StartsWith(@"\\", StringComparison.Ordinal) &&
                unc[2..].Split('\\', 3) is [_, var share, ..] && share.Equals("pipe", StringComparison.OrdinalIgnoreCase);
    }

    public static AccountFile Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new AccountFileException(AccountFileError.TooLarge);
        string input;
        try { input = Utf8.GetString(bytes).Replace("\r\n", "\n", StringComparison.Ordinal); }
        catch (DecoderFallbackException) { throw new AccountFileException(AccountFileError.Unreadable); }

        var bom = input.StartsWith('\uFEFF');
        JsonDocument? document;
        try { document = JsonDocument.Parse(bom ? input[1..] : input); }
        catch (JsonException) { document = null; }
        using var header = document;
        if (header?.RootElement is not { ValueKind: JsonValueKind.Object } raw)
        {
            // A truncated export can still identify itself by its first line.
            if (input.StartsWith("{\n  \"app\": \"AgentsSessionHopper\",", StringComparison.Ordinal))
                throw new AccountFileException(AccountFileError.OtherApp);
            throw new AccountFileException(input.StartsWith("{\n  \"app\": \"AgentsMonitor\",", StringComparison.Ordinal)
                ? AccountFileError.Damaged : AccountFileError.NotOurs);
        }

        try
        {
            // Inspect the root before materializing its dictionary. Duplicate keys with a matching
            // app and format fail the canonical comparison, even when the two values agree.
            var app = raw.TryGetProperty("app", out var appNode) && appNode.ValueKind == JsonValueKind.String ? appNode.GetString() : null;
            if (app == "AgentsSessionHopper") throw new AccountFileException(AccountFileError.OtherApp);
            if (app != App) throw new AccountFileException(AccountFileError.NotOurs);
            if (!raw.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number)
                throw new AccountFileException(AccountFileError.Format);
            var comparison = format.TryGetDecimal(out var number) ? number.CompareTo(1m) : format.GetDouble().CompareTo(1d);
            if (comparison > 0) throw new AccountFileException(AccountFileError.NewerFormat);
            if (comparison < 0) throw new AccountFileException(AccountFileError.Format);
            var root = JsonObject.Create(raw)!;
            if (bom || root["accounts"] is not JsonArray items || items.Any(item => item is not JsonObject) ||
                root["settings"] is not JsonObject settings || Canonical(items.Cast<JsonObject>(), settings) != input)
                throw new AccountFileException(AccountFileError.Damaged);
            return ReadValues(items.Cast<JsonObject>(), settings);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
        {
            throw new AccountFileException(AccountFileError.Damaged);
        }
    }

    private static AccountFile ReadValues(IEnumerable<JsonObject> items, JsonObject settings)
    {
        var accounts = new List<Entry>();
        foreach (var item in items)
        {
            var name = Json.Str(item, "name");
            if (item.ContainsKey("name") && (name is null || !SafeName(name))) throw new AccountFileException(AccountFileError.Name);
            if (Providers.Parse(Json.Str(item, "provider")) is not { } provider ||
                Placements.Parse(Json.Str(item, "placement")) is not { } placement ||
                StoredJson.Boolean(item["desktopAlerts"]) is not { } alerts)
                throw new AccountFileException(AccountFileError.Account);
            var folder = Json.Str(item, "folder");
            if (item.ContainsKey("folder") && (folder is null || !ValidFolder(folder, provider)))
                throw new AccountFileException(AccountFileError.Folder);
            var own = item.ContainsKey("ownLogin");
            var valid = provider switch
            {
                Provider.Claude => folder is null ? StoredJson.Boolean(item["ownLogin"]) == true : !own,
                Provider.Codex => folder is not null && !own,
                Provider.Gemini => folder is null && !own,
                _ => false,
            };
            if (!valid) throw new AccountFileException(AccountFileError.Account);
            accounts.Add(new(name, provider, placement, alerts, folder, own));
        }

        if (settings["thresholds"] is not JsonObject || settings["look"] is not JsonObject ||
            settings["alertStyles"] is not JsonObject styles || styles.Any(s => Names.Parse<AlertCase>(s.Key) is null))
            throw new AccountFileException(AccountFileError.Setting);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in AccountFileSetting.Fields)
        {
            var node = field.Extract(settings);
            if (node is null && field.Optional) continue;
            if (field.Parse(node) is not { } value || !field.Allows(value))
                throw new AccountFileException(AccountFileError.Setting);
            values.Add(field.Key, value);
        }
        if (AccountFileSetting.Int(values["thresholds.warning"]) >= AccountFileSetting.Int(values["thresholds.critical"]))
            throw new AccountFileException(AccountFileError.Setting);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        var hasGemini = false;
        foreach (var entry in accounts)
        {
            if (entry.Name is { } name && !names.Add(AsciiFold(name))) throw new AccountFileException(AccountFileError.DuplicateName);
            if (entry.Folder is { } folder && !folders.Add(AsciiFold(folder))) throw new AccountFileException(AccountFileError.DuplicateFolder);
            if (entry.Provider != Provider.Gemini) continue;
            if (hasGemini) throw new AccountFileException(AccountFileError.DuplicateGemini);
            hasGemini = true;
        }
        if (accounts.Count > MaxAccounts) throw new AccountFileException(AccountFileError.TooManyAccounts);
        return new(accounts, values);
    }

    internal static string AsciiFold(string value) =>
        string.Create(value.Length, value, (dest, text) =>
        {
            for (int i = 0; i < text.Length; i++) dest[i] = text[i] is >= 'A' and <= 'Z' ? (char)(text[i] + 32) : text[i];
        });

    internal static bool SafeName(string name)
    {
        if (name.Length == 0) return false;
        int count = 0, word = 0;
        bool followsAsciiWord = false;
        for (var rest = name.AsSpan(); !rest.IsEmpty;)
        {
            if (Rune.DecodeFromUtf16(rest, out var unit, out int length) != OperationStatus.Done) return false;
            if (++count > 64 || Rune.GetUnicodeCategory(unit) == UnicodeCategory.Control ||
                unit.Value is '@' or '/' or '\\' or 0x061c or 0x200e or 0x200f or >= 0x2028 and <= 0x202e or >= 0x2066 and <= 0x2069)
                return false;
            if (!followsAsciiWord && rest.Length >= 3 && rest[0] is ('s' or 'S') && rest[1] is ('k' or 'K') && rest[2] == '-') return false;
            followsAsciiWord = unit.IsAscii && char.IsAsciiLetterOrDigit((char)unit.Value);
            rest = rest[length..];
            // Foundation's whitespace set also includes zero-width space.
            word = Rune.IsWhiteSpace(unit) || unit.Value == 0x200b ? 0 : word + 1;
            if (word >= 32) return false;
        }
        return true;
    }

    internal static bool ValidFolder(string folder, Provider provider)
    {
        var folded = AsciiFold(folder);
        if (provider.ConfigDirPrefix() is not { } prefix || folded == ".claude-mcp-store" ||
            !folded.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var rest = folded[prefix.Length..];
        if (rest.All(char.IsAsciiDigit)) return rest.Length < 32;
        if (!Regex.IsMatch(rest, @"\A-[a-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant) ||
            rest.Contains("..", StringComparison.Ordinal) || rest.EndsWith('.')) return false;
        var suffix = rest[1..];
        return !Regex.IsMatch(suffix, @"(?<![a-z0-9])sk-", RegexOptions.CultureInvariant) &&
            !suffix.Split('-', '_', '.').Any(word => word.Length >= 32);
    }

    internal static string? PortableFolder(string path, Provider provider, string home)
    {
        if (InWsl(path) || InWsl(home)) return null;
        string full = path.Replace('/', '\\').TrimEnd('\\'), prefix = home.Replace('/', '\\').TrimEnd('\\') + "\\";
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var folder = full[prefix.Length..];
        return ValidFolder(folder, provider) ? folder : null;
    }

    public static FolderFact ProbeFolder(string folder, string home)
    {
        bool claude = ValidFolder(folder, Provider.Claude);
        if ((!claude && !ValidFolder(folder, Provider.Codex)) || InWsl(home)) return FolderFact.Blocked;
        try
        {
            if (OperatingSystem.IsWindows() && !SafeHome(new DirectoryInfo(home))) return FolderFact.Blocked;
            var path = Path.Combine(home, folder);
            if (!SafeItem(path, directory: true, out var exists)) return FolderFact.Blocked;
            if (!ClaudeProfiles.SafeAccountFilePaths(path, home, claude, defaultClaude: AsciiFold(folder) == ".claude", exists))
                return FolderFact.Blocked;
            return exists ? FolderFact.Folder : FolderFact.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return FolderFact.Blocked;
        }
    }

    /// <summary>Inspect directory entry names to keep the exact spelling of a real profile folder.</summary>
    internal static (Dictionary<string, FolderFact> Facts, Dictionary<string, string> Spellings) InspectFolders(
        IEnumerable<string> folders, string home)
    {
        var wanted = folders.ToArray();
        var facts = new Dictionary<string, FolderFact>(StringComparer.Ordinal);
        var spellings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wanted.Length == 0) return (facts, spellings);
        ILookup<string, string> entries = Array.Empty<string>().ToLookup(AsciiFold, StringComparer.Ordinal);
        try
        {
            if (!InWsl(home) && (!OperatingSystem.IsWindows() || SafeHome(new DirectoryInfo(home))))
                entries = Directory.EnumerateFileSystemEntries(home).Select(Path.GetFileName).OfType<string>()
                    .ToLookup(AsciiFold, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        foreach (var folder in wanted)
        {
            var matches = entries[AsciiFold(folder)];
            var spelling = matches.Contains(folder, StringComparer.Ordinal) ? folder : matches.Count() == 1 ? matches.First() : null;
            if (spelling is null && matches.Any())
            {
                facts[folder] = FolderFact.Blocked;
                continue;
            }
            var fact = ProbeFolder(spelling ?? folder, home);
            facts[folder] = spelling is null && fact == FolderFact.Folder ? FolderFact.Blocked : fact;
            if (fact == FolderFact.Folder && spelling is not null && spelling != folder) spellings[folder] = spelling;
        }
        return (facts, spellings);
    }

    // Check from the volume inward, so probing a name never traverses an ancestor junction into WSL.
    private static bool SafeHome(DirectoryInfo home) => home.Parent is not { } parent ||
        SafeHome(parent) && SafeItem(home.FullName, directory: true, out _);

    private static bool InWsl(string path) => Paths.InWsl(OrdinaryUnc(path.Replace('/', '\\')));

    private static string OrdinaryUnc(string path) => path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        ? @"\\" + path[8..] : path;

    internal static bool SafeItem(string path, bool directory, out bool exists)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            exists = true;
            return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
                attributes.HasFlag(FileAttributes.Directory) == directory;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            exists = false;
            return true;
        }
    }

    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char unit in value)
        {
            switch (unit)
            {
                case '"' or '\\': text.Append('\\').Append(unit); break;
                case >= ' ' and <= '~': text.Append(unit); break;
                default: text.Append("\\u").Append(((int)unit).ToString("x4", CultureInfo.InvariantCulture)); break;
            }
        }
        return text.Append('"').ToString();
    }

    private static string Scalar(JsonNode? value)
    {
        switch (value?.GetValueKind())
        {
            case JsonValueKind.String: return Quote(value.GetValue<string>());
            case JsonValueKind.True: return "true";
            case JsonValueKind.False: return "false";
            case JsonValueKind.Number:
                if (decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                    Math.Abs(number) < 100_000_000_000_000_000_000m)
                    return Math.Round(number, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);
                break;
        }
        throw new AccountFileException(AccountFileError.Damaged);
    }

    private static string Object(JsonObject fields, IEnumerable<string> order, int depth, Func<string, JsonNode?, string> render)
    {
        var indent = new string(' ', depth * 2);
        var lines = order.Where(fields.ContainsKey).Select(key => $"{indent}  {Quote(key)}: {render(key, fields[key])}").ToArray();
        return lines.Length == 0 ? "{}" : "{\n" + string.Join(",\n", lines) + "\n" + indent + "}";
    }

    private static string Canonical(IEnumerable<JsonObject> accounts, JsonObject settings)
    {
        var items = accounts.Select(a => Object(a, AccountKeys, 2, (_, value) => Scalar(value))).ToArray();
        var array = items.Length == 0 ? "[]" : "[\n    " + string.Join(",\n    ", items) + "\n  ]";
        var settingsText = Object(settings, SettingsKeys, 1, (key, value) =>
        {
            if (key is not ("thresholds" or "look" or "newKeys" or "alertStyles")) return Scalar(value);
            if (value is not JsonObject nested) throw new AccountFileException(AccountFileError.Damaged);
            var order = key == "alertStyles" ? nested.Select(p => p.Key).Order(StringComparer.Ordinal) :
                AccountFileSetting.Fields.Where(f => f.Group == key).Select(f => f.Name);
            return Object(nested, order, 2, (_, leaf) => Scalar(leaf));
        });
        var head = "{\n  \"app\": \"AgentsMonitor\",\n  \"format\": 1,\n  \"check\": ";
        var tail = $",\n  \"accounts\": {array},\n  \"settings\": {settingsText}\n}}\n";
        // FNV-1a of the ASCII canonical text with an empty check value. Detects damage only.
        ulong hash = 0xcbf29ce484222325;
        foreach (var c in head + "\"\"" + tail) hash = unchecked((hash ^ c) * 0x100000001b3);
        return head + Quote(hash.ToString("x16", CultureInfo.InvariantCulture)) + tail;
    }
}

/// <summary>The explicit settings allowlist is also the list of leaves preview and undo may touch.</summary>
internal sealed record AccountFileSetting(string Key, AccountFileSetting.Kind Type, Func<Settings, string?> Get,
    Func<Settings, string?, Settings> Set, Func<string, bool> Allows, bool Optional = false)
{
    internal enum Kind { Integer, Boolean, String }
    internal string? Group { get; } = Key.Contains('.') ? Key[..Key.IndexOf('.')] : null;
    internal string Name { get; } = Key[(Key.LastIndexOf('.') + 1)..];

    internal static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);
    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Text(bool value) => value ? "true" : "false";

    private static AccountFileSetting Integer(string key, Func<Settings, int> get, Func<Settings, int, Settings> set,
        int min, int max) => new(key, Kind.Integer, s => Text(get(s)), (s, v) => v is not null ? set(s, Int(v)) : s,
            v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && i >= min && i <= max);

    private static AccountFileSetting Bool(string key, Func<Settings, bool> get, Func<Settings, bool, Settings> set) =>
        new(key, Kind.Boolean, s => Text(get(s)), (s, v) => v is not null ? set(s, v == "true") : s, v => v is "true" or "false");

    private static AccountFileSetting Choice<T>(string key, Func<Settings, T> get, Func<Settings, T, Settings> set) where T : struct, Enum =>
        new(key, Kind.String, s => Names.Of(get(s)), (s, v) => Names.Parse<T>(v) is { } choice ? set(s, choice) : s,
            v => Names.Parse<T>(v) is not null);

    internal string? Parse(JsonNode? value) => Type switch
    {
        Kind.Integer when StoredJson.WholeInt(value) is { } integer => Text(integer),
        Kind.Boolean when StoredJson.Boolean(value) is { } flag => Text(flag),
        Kind.String => Json.Str(value),
        _ => null,
    };

    internal JsonNode? Extract(JsonObject fields) => (Group is { } group ? fields[group] as JsonObject : fields)?[Name];

    internal void Insert(JsonObject fields, string text)
    {
        if (Group is { } group)
        {
            if (fields[group] is not JsonObject) fields[group] = new JsonObject();
            fields = (JsonObject)fields[group]!;
        }
        fields[Name] = Type switch
        {
            Kind.Integer => JsonValue.Create(Int(text)),
            Kind.Boolean => JsonValue.Create(text == "true"),
            _ => JsonValue.Create(text),
        };
    }

    internal static IReadOnlyList<string> PortableStyleNames { get; } = ["meter", "hairline", "capsule", "island"];
    internal static bool PortableStyle(string? value) => value is not null && PortableStyleNames.Contains(value, StringComparer.Ordinal);

    private static AccountFileSetting Style(string name) => new("alertStyles." + name, Kind.String,
        s => s.AlertStyles.GetValueOrDefault(name), (s, value) =>
        {
            var styles = new Dictionary<string, string>(s.AlertStyles, StringComparer.Ordinal);
            if (value is null) styles.Remove(name);
            else styles[name] = value;
            return s with { AlertStyles = styles };
        }, PortableStyle, Optional: true);

    internal static readonly IReadOnlyList<AccountFileSetting> Fields =
    [
        new("pollSeconds", Kind.Integer, s => Text(s.PollSeconds),
            (s, v) => v is not null ? s with { PollSeconds = Int(v) } : s,
            v => v is "30" or "60" or "180" or "300" or "600", Optional: true),
        Integer("thresholds.warning", s => s.Thresholds.Warning, (s, v) => s with { Thresholds = s.Thresholds with { Warning = v } }, 1, 99),
        Integer("thresholds.critical", s => s.Thresholds.Critical, (s, v) => s with { Thresholds = s.Thresholds with { Critical = v } }, 1, 100),
        Bool("menuBarShowSpend", s => s.MenuBarShowSpend, (s, v) => s with { MenuBarShowSpend = v }),
        Integer("look.popoverWidth", s => s.Look.PopoverWidth, (s, v) => s with { Look = s.Look with { PopoverWidth = v } }, 420, 560),
        Integer("look.cardGap", s => s.Look.CardGap, (s, v) => s with { Look = s.Look with { CardGap = v } }, 0, 14),
        Integer("look.cardPadding", s => s.Look.CardPadding, (s, v) => s with { Look = s.Look with { CardPadding = v } }, 2, 14),
        Integer("look.cardRadius", s => s.Look.CardRadius, (s, v) => s with { Look = s.Look with { CardRadius = v } }, 0, 16),
        Integer("look.nameWidth", s => s.Look.NameWidth, (s, v) => s with { Look = s.Look with { NameWidth = v } }, 70, 150),
        Bool("look.providerStripe", s => s.Look.ProviderStripe, (s, v) => s with { Look = s.Look with { ProviderStripe = v } }),
        Bool("look.providerLogo", s => s.Look.ProviderLogo, (s, v) => s with { Look = s.Look with { ProviderLogo = v } }),
        Choice("look.order", s => s.Look.Order, (s, v) => s with { Look = s.Look with { Order = v } }),
        Bool("look.dimBlocked", s => s.Look.DimBlocked, (s, v) => s with { Look = s.Look with { DimBlocked = v } }),
        Integer("look.barThickness", s => s.Look.BarThickness, (s, v) => s with { Look = s.Look with { BarThickness = v } }, 2, 10),
        Choice("look.barStyle", s => s.Look.BarStyle, (s, v) => s with { Look = s.Look with { BarStyle = v } }),
        Choice("look.barColor", s => s.Look.BarColor, (s, v) => s with { Look = s.Look with { BarColor = v } }),
        Bool("look.barLabels", s => s.Look.BarLabels, (s, v) => s with { Look = s.Look with { BarLabels = v } }),
        Integer("look.percentSize", s => s.Look.PercentSize, (s, v) => s with { Look = s.Look with { PercentSize = v } }, 10, 15),
        Choice("look.resetPlacement", s => s.Look.ResetPlacement, (s, v) => s with { Look = s.Look with { ResetPlacement = v } }),
        Choice("look.resetFormat", s => s.Look.ResetFormat, (s, v) => s with { Look = s.Look with { ResetFormat = v } }),
        Choice("look.resetPrefix", s => s.Look.ResetPrefix, (s, v) => s with { Look = s.Look with { ResetPrefix = v } }),
        Integer("look.captionSize", s => s.Look.CaptionSize, (s, v) => s with { Look = s.Look with { CaptionSize = v } }, 9, 12),
        Choice("look.captionColor", s => s.Look.CaptionColor, (s, v) => s with { Look = s.Look with { CaptionColor = v } }),
        Integer("look.warnFrom", s => s.Look.WarnFrom, (s, v) => s with { Look = s.Look with { WarnFrom = v } }, 50, 95),
        Integer("look.blockedAt", s => s.Look.BlockedAt, (s, v) => s with { Look = s.Look with { BlockedAt = v } }, 90, 100),
        Bool("look.popoverGlyph", s => s.Look.PopoverGlyph, (s, v) => s with { Look = s.Look with { PopoverGlyph = v } }),
        Choice("look.chevron", s => s.Look.Chevron, (s, v) => s with { Look = s.Look with { Chevron = v } }),
        Bool("look.expandOne", s => s.Look.ExpandOne, (s, v) => s with { Look = s.Look with { ExpandOne = v } }),
        Bool("look.detailEmail", s => s.Look.DetailEmail, (s, v) => s with { Look = s.Look with { DetailEmail = v } }),
        Bool("look.detailLimits", s => s.Look.DetailLimits, (s, v) => s with { Look = s.Look with { DetailLimits = v } }),
        Bool("look.detailResetDate", s => s.Look.DetailResetDate, (s, v) => s with { Look = s.Look with { DetailResetDate = v } }),
        Bool("look.detailPace", s => s.Look.DetailPace, (s, v) => s with { Look = s.Look with { DetailPace = v } }),
        Bool("look.detailSparklines", s => s.Look.DetailSparklines, (s, v) => s with { Look = s.Look with { DetailSparklines = v } }),
        Bool("look.detailExtraUsage", s => s.Look.DetailExtraUsage, (s, v) => s with { Look = s.Look with { DetailExtraUsage = v } }),
        Choice("look.markScope", s => s.Look.MarkScope, (s, v) => s with { Look = s.Look with { MarkScope = v } }),
        Choice("look.markStyle", s => s.Look.MarkStyle, (s, v) => s with { Look = s.Look with { MarkStyle = v } }),
        Integer("look.markSize", s => s.Look.MarkSize, (s, v) => s with { Look = s.Look with { MarkSize = v } }, 5, 14),
        Integer("look.markGap", s => s.Look.MarkGap, (s, v) => s with { Look = s.Look with { MarkGap = v } }, 1, 8),
        Choice("look.markColor", s => s.Look.MarkColor, (s, v) => s with { Look = s.Look with { MarkColor = v } }),
        Choice("look.markSource", s => s.Look.MarkSource, (s, v) => s with { Look = s.Look with { MarkSource = v } }),
        Choice("look.markBlocked", s => s.Look.MarkBlocked, (s, v) => s with { Look = s.Look with { MarkBlocked = v } }),
        Choice("look.markFollowed", s => s.Look.MarkFollowed, (s, v) => s with { Look = s.Look with { MarkFollowed = v } }),
        Bool("look.markProviderGap", s => s.Look.MarkProviderGap, (s, v) => s with { Look = s.Look with { MarkProviderGap = v } }),
        new("look.numberFollows", Kind.String, s => s.Look.NumberFollows,
            (s, v) => v is null ? s : s with { Look = s.Look with { NumberFollows = v } },
            v => v is NumberFollow.MostRoom or NumberFollow.Worst or NumberFollow.Local, Optional: true),
        Choice("look.numberSource", s => s.Look.NumberSource, (s, v) => s with { Look = s.Look with { NumberSource = v } }),
        Choice("look.numberVisible", s => s.Look.NumberVisible, (s, v) => s with { Look = s.Look with { NumberVisible = v } }),
        Bool("look.numberGlyph", s => s.Look.NumberGlyph, (s, v) => s with { Look = s.Look with { NumberGlyph = v } }),
        Bool("toastEnabled", s => s.ToastEnabled, (s, v) => s with { ToastEnabled = v }),
        Bool("soundEnabled", s => s.SoundEnabled, (s, v) => s with { SoundEnabled = v }),
        Bool("extraUsageAlerts", s => s.ExtraUsageAlerts, (s, v) => s with { ExtraUsageAlerts = v }),
        Bool("alertsEnabled", s => s.AlertsEnabled, (s, v) => s with { AlertsEnabled = v }),
        Bool("warningAlerts", s => s.WarningAlerts, (s, v) => s with { WarningAlerts = v }),
        Bool("criticalAlerts", s => s.CriticalAlerts, (s, v) => s with { CriticalAlerts = v }),
        Choice("providerBadge", s => s.ProviderBadge, (s, v) => s with { ProviderBadge = v }),
        Bool("providerColors", s => s.ProviderColors, (s, v) => s with { ProviderColors = v }),
        // Not in the files of an earlier version.
        new("newKeys.placement", Kind.String, s => s.NewKeys.Placement.Stored(),
            (s, v) => Placements.Parse(v) is { } placement ? s with { NewKeys = s.NewKeys with { Placement = placement } } : s,
            v => Placements.Parse(v) is not null, Optional: true),
        new("newKeys.counted", Kind.Boolean, s => Text(s.NewKeys.Counted),
            (s, v) => v is "true" or "false" ? s with { NewKeys = s.NewKeys with { Counted = v == "true" } } : s,
            v => v is "true" or "false", Optional: true),
        .. Enum.GetValues<AlertCase>().Select(alert => Style(Names.Of(alert))),
        Bool("groupAlwaysExpanded", s => s.GroupAlwaysExpanded, (s, v) => s with { GroupAlwaysExpanded = v }),
    ];
}
