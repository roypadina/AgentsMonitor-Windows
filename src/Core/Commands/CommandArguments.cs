namespace AgentsMonitor;

internal sealed partial class CommandArguments
{
    private static readonly string[] Values = ("provider min since every name to before after show-in desktop-alerts " +
        "ntfy-alerts counted keys when-collapsed kind scope window unit amount level").Split(' ');
    private static readonly string[] Flags = "json help emails dry-run wait first last yes all clear accounts-only".Split(' ');
    private static readonly string[] Move = "to before after first last".Split(' ');
    private static readonly string[] Rule = "kind scope window unit amount level".Split(' ');
    private readonly Dictionary<string, string> options = [];

    public string Verb { get; } = "";
    public string Action { get; } = "";
    public string[] Words { get; } = [];
    public int FileIndex { get; }
    public bool Help => Verb == "" || Has("help");
    public bool Json => Has("json");
    public bool NeedsApp => Verb == "refresh" || Action is "add" or "rename" or "move" or "set" or "remove" or "edit" or "enable" or "disable" or "reset" or "export" or "import";
    public bool Has(string key) => options.ContainsKey(key);
    public string? this[string key] => options.GetValueOrDefault(key);

    public CommandArguments(string[] args)
    {
        if (args.Length == 0 || args is ["--help"]) return;
        if (args is ["--version"]) { Verb = "version"; return; }
        Verb = AccountFile.AsciiFold(args[0]);
        var positional = new List<(string Word, int Index)>();
        bool open = true;
        for (int i = 1; i < args.Length; i++)
        {
            string word = args[i];
            if (open && word == "--") { open = false; continue; }
            if (!open || !word.StartsWith("--", StringComparison.Ordinal)) { positional.Add((word, i)); continue; }
            var parts = word[2..].Split('=', 2);
            string key = parts[0];
            bool takesValue = Values.Contains(key);
            if (!takesValue && !Flags.Contains(key)) throw CommandFailure.Usage("Unknown option. Use --help.");
            if (Has(key)) throw CommandFailure.Usage($"--{key} may be given once.");
            if (takesValue)
            {
                if (parts.Length == 2) options[key] = parts[1];
                else
                {
                    if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                        throw CommandFailure.Usage($"--{key} needs a value.");
                    options[key] = args[i];
                }
            }
            else
            {
                if (parts.Length != 1) throw CommandFailure.Usage($"--{key} takes no value.");
                options[key] = "";
            }
        }
        if (Verb is "accounts" or "keys" or "totals" or "rules" or "settings")
        {
            Action = positional.Count == 0 ? "list" : AccountFile.AsciiFold(positional[0].Word);
            if (positional.Count > 0) positional.RemoveAt(0);
        }
        Words = positional.Select(p => p.Word).ToArray();
        FileIndex = positional.FirstOrDefault().Index;
        Validate();
    }

    private void Validate()
    {
        const int many = int.MaxValue;
        var (min, max, extra, syntax) = (Verb, Action) switch
        {
            ("status" or "alerts", "") or ("keys" or "totals" or "rules" or "settings", "list") or ("settings", "path") => (0, 0, "", Verb),
            ("room", "") => (0, 0, "provider min emails", "room [--provider P] [--min N] [--emails]"),
            ("accounts", "list") => (0, 0, "emails", "accounts [list] [--emails]"),
            ("accounts", "show") => (1, 1, "emails", "accounts show <account> [--emails]"),
            ("history", "") => (1, 1, "since every", "history <account> [--since 24h|7d|<date>] [--every hour|day]"),
            ("refresh", "") => (0, 0, "wait", "refresh [--wait]"),
            ("accounts", "add") => (1, 1, "provider name", "accounts add <folder> [--provider claude|openai] [--name N]"),
            ("accounts", "rename") => (2, 2, "", "accounts rename <account> <name>"),
            ("accounts" or "keys", "move") => (1, 1, string.Join(' ', Move), $"{Verb} move <id> --to <position>|--before <id>|--after <id>|--first|--last"),
            ("accounts", "set") => (1, 1, "show-in desktop-alerts ntfy-alerts", "accounts set <account> [--show-in P] [--desktop-alerts on|off] [--ntfy-alerts on|off]"),
            ("keys", "rename") => (Has("clear") ? 1 : 2, Has("clear") ? 1 : 2, "clear", "keys rename <ref> <name>|--clear"),
            ("keys", "set") => (1, many, "show-in counted", "keys set <ref>… [--show-in P] [--counted on|off]"),
            ("accounts" or "totals" or "rules", "remove") => (1, 1, "yes", $"{Verb} remove <id> --yes"),
            ("totals", "add" or "edit") => (1, 1, Action == "edit" ? "keys when-collapsed name" : "keys when-collapsed",
                $"totals {Action} {(Action == "add" ? "<name>" : "<id> [--name N]")} [--keys ref,ref,…] [--when-collapsed on|off]"),
            ("rules", "add" or "edit") => (Action == "add" ? 0 : 1, Action == "add" ? 0 : 1, string.Join(' ', Rule),
                $"rules {Action} {(Action == "edit" ? "<id> " : "")}[--kind K] [--scope S] [--window W] [--unit U] --amount N [--level L]"),
            ("rules", "enable" or "disable") => (1, 1, "", $"rules {Action} <id>"),
            ("settings", "describe") => (0, 1, "", "settings describe [<key>]"),
            ("settings", "get") => (1, 1, "", "settings get <key>"),
            ("settings", "set") => (2, many, "", "settings set <key> <value> [<key> <value>…]"),
            ("settings", "reset") => (Has("all") ? 0 : 1, Has("all") ? 0 : many, "all yes", "settings reset <key>…|--all --yes"),
            ("settings", "export") => (1, 1, "", "settings export <file>|-"),
            ("settings", "import") => (1, 1, "accounts-only yes", "settings import <file>|- [--accounts-only] [--dry-run] --yes"),
            _ => throw CommandFailure.Usage("Unknown command. Use --help.")
        };
        var extras = extra.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var allowed = extras.Concat(NeedsApp ? ["json", "help", "dry-run"] : new[] { "json", "help" });
        if (options.Keys.Except(allowed).Order(StringComparer.Ordinal).FirstOrDefault() is { } invalid)
            throw CommandFailure.Usage($"--{invalid} is unavailable here. Use --help.");
        if (Help) return;
        if (Words.Length < min || Words.Length > max ||
            (Verb, Action) switch
            {
                ("settings", "set") => Words.Length % 2 != 0,
                (_, "move") => Move.Count(Has) != 1,
                (_, "remove") => !Has("yes"),
                ("settings", "import") => !Has("yes") && !Has("dry-run"),
                ("settings", "reset") => Has("all") && !Has("yes"),
                ("rules", "add") => !Has("amount"),
                ("accounts" or "keys", "set") or ("totals" or "rules", "edit") => !extras.Any(Has),
                _ => false
            }) throw CommandFailure.Usage($"Use {syntax}.");

        if (Verb == "settings" && Action is "set" or "reset")
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            int stride = Action == "set" ? 2 : 1;
            for (int i = 0; i < Words.Length; i += stride)
                if (!keys.Add(AccountFile.AsciiFold(Words[i]))) throw CommandFailure.Usage("Give each setting once.");
        }
    }
}
