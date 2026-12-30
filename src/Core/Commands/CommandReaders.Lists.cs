using System.Globalization;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;
using static AgentsMonitor.CommandState;

namespace AgentsMonitor;

internal sealed partial class CommandReaders
{
    private sealed record Series(JsonObject Limit, List<(double Time, int Used)> Points, SortedDictionary<double, int> Buckets);

    public CommandAnswer History()
    {
        var account = CommandEngine.Account(args.Words[0], state);
        var raw = args["since"] ?? "24h";
        var cap = now.AddDays(-90);
        var since = AccountFile.AsciiFold(raw) switch
        {
            "24h" => now.AddDays(-1), "7d" => now.AddDays(-7),
            _ when Json.IsoDate(raw.Length == 10 ? raw + "T00:00:00Z" : raw) is { } date => date < cap ? cap : date,
            _ => throw CommandFailure.Invalid("Use 24h, 7d or an ISO 8601 date for --since.")
        };
        int bucket = (args["every"] is { } every ? AccountFile.AsciiFold(every) : null) switch
        {
            null => 0, "hour" => 3600, "day" => 86400,
            _ => throw CommandFailure.Invalid("Use hour or day for --every.")
        };
        var series = new SortedDictionary<string, Series>(StringComparer.Ordinal);
        int count = 0;
        foreach (var sample in Samples(account).Where(sample => sample.Date >= since && sample.Date <= now))
        {
            foreach (var limit in sample.ToSnapshot().Limits)
            {
                if (!series.TryGetValue(limit.Id, out var row))
                {
                    row = new Series(Limit(limit, Outside), [], []);
                    series.Add(limit.Id, row);
                }
                int used = Math.Clamp(limit.Percent, 0, 100);
                if (bucket == 0) { row.Points.Add((sample.T, used)); count++; }
                else
                {
                    double start = Math.Floor(sample.T / bucket) * bucket;
                    if (row.Buckets.TryGetValue(start, out int previous)) row.Buckets[start] = Math.Max(previous, used);
                    else { row.Buckets.Add(start, used); count++; }
                }
                if (count > 5000) throw CommandFailure.Invalid("History exceeds 5,000 points. Use --every hour or day, or a shorter interval.");
            }
        }
        var text = new CommandText();
        if (!running) text.Lines.Add(ClosedLine);
        text.Lines.Add($"History for {PrivateAccount(account)}: {count} points.");
        var rows = Arr(series.Values, row =>
        {
            var limit = row.Limit;
            string label = Label(limit);
            text.Lines.Add(label);
            text.Outside(S(limit, "model"));
            text.Outside(S(limit, "rawKind"));
            var points = bucket == 0 ? row.Points : row.Buckets.Select(p => (Time: p.Key, Used: p.Value));
            return Obj(("kind", limit["kind"]), ("label", label), ("untrusted", UntrustedLimit(limit)),
                ("points", Arr(points, p =>
                {
                    var date = Date(Json.FromEpoch(p.Time));
                    text.Lines.Add($"  {Text(date)}  {p.Used}%");
                    return new JsonArray(date, p.Used);
                })));
        });
        return Answer(Obj(("series", rows)), text.Output);
    }

    public CommandAnswer Keys()
    {
        var text = new CommandText();
        if (!running) text.Lines.Add(ClosedLine);
        if (state.Keys.Count == 0) text.Lines.Add("No keys.");
        var rows = Arr(state.Keys.OfType<JsonObject>(), key =>
        {
            var name = PrivateName(S(key, "name"));
            var placement = ShowIn(S(key, "placement"));
            string count = B(key, "counted") ? "counted" : "excluded from the total";
            string age = B(key, "stale") ? " · stale" : "";
            var today = N(key, "today");
            var week = N(key, "week");
            var month = N(key, "month");
            text.Lines.Add($"{name ?? "Key"} [{Ref(key)}] · {placement} · {count}{age}");
            text.Lines.Add($"  Today {MoneyText(today)} · Week {MoneyText(week)} · Month {MoneyText(month)}");
            text.Outside(S(key, "outsideName"));
            text.Outside(S(key, "error"));
            return Obj(("ref", key["ref"]), ("name", name), ("provider", Ref(key).StartsWith("or:", StringComparison.Ordinal) ? "openrouter" : "anthropic"),
                ("showIn", placement), ("counted", key["counted"]), ("today", Money(today)), ("week", Money(week)),
                ("month", Money(month)), ("stale", key["stale"]), ("untrusted", Obj(("name", key["outsideName"]), ("error", key["error"]))));
        });
        var total = SpendTotals.Main(TotalLines(), Sources());
        var balance = N(state.Document, "balance");
        text.Lines.Add($"Balance: {MoneyText(balance)}.");
        text.Lines.Add($"Total this month: {MoneyText(TotalMonth(total))}.");
        return Answer(Obj(("keys", rows), ("balance", Money(balance)), ("currency", "USD"), ("total", TotalObject(total))), text.Output);
    }

    public CommandAnswer Totals()
    {
        var lines = new List<string>();
        if (!running) lines.Add(ClosedLine);
        var keys = TotalLines();
        var sources = Sources();
        var total = SpendTotals.Main(keys, sources);
        lines.Add($"Total this month: {MoneyText(TotalMonth(total))}.");
        var groups = Arr(state.Totals.Select(SpendGroup.Read).OfType<SpendGroup>(), group =>
        {
            var value = SpendTotals.Group(group, keys, sources);
            string? name = PrivateName(group.Name);
            lines.Add($"{name ?? "Total"} [{Json.Id(group.Id)}] · {MoneyText(TotalMonth(value))} this month");
            return Obj(("id", Json.Id(group.Id)), ("name", name), ("keys", Arr(group.Members, r => r.ToString())),
                ("whenCollapsed", group.ShowsWhenCollapsed), ("total", TotalObject(value)));
        });
        return Answer(Obj(("total", TotalObject(total)), ("groups", groups)), CommandText.Join(lines));
    }

    private SpendSources Sources() => new(Source("openRouter"), Source("anthropic"));
    private ProviderData Source(string provider) => S(state.Document["sources"], provider) switch
    {
        "ok" => ProviderData.Ok, "stale" => ProviderData.OkStale, "waiting" => ProviderData.NotLoaded, _ => ProviderData.Off
    };

    private KeyLine[] TotalLines() => state.Keys.OfType<JsonObject>()
        .Where(key => Source("openRouter") != ProviderData.NotLoaded || !Ref(key).StartsWith("or:", StringComparison.Ordinal))
        .Select(key => new KeyLine(KeyRef.Parse(Ref(key))!.Value, S(key, "name") ?? "", Placements.Parse(S(key, "placement")) ?? AgentsMonitor.Placement.More,
            B(key, "counted"), N(key, "today"), N(key, "week"), N(key, "month"), B(key, "stale"))).ToArray();

    private static double? TotalMonth(SpendTotal total) => total.Keys == 0 && total.Unread > 0 ? null : total.Month;
    private static string MoneyText(double? amount) => amount is null ? "unread" : "USD " + Text(Money(amount));

    private static JsonObject TotalObject(SpendTotal total)
    {
        bool unread = TotalMonth(total) is null;
        return Obj(("today", Money(unread ? null : total.Today)), ("week", Money(unread ? null : total.Week)),
            ("month", Money(TotalMonth(total))), ("currency", "USD"), ("complete", !total.IsPartial && total.Missing == 0 && total.Off == 0),
            ("unread", total.Unread), ("missing", total.Missing), ("off", total.Off), ("stale", total.Stale));
    }

    public CommandAnswer Rules()
    {
        var lines = new List<string>();
        if (!running) lines.Add(ClosedLine);
        if (state.Rules.Count == 0) lines.Add("No spend rules.");
        var rows = Arr(state.Rules.Select(SpendRule.Read).OfType<SpendRule>(), rule =>
        {
            string subject = rule.Kind == SpendRuleKind.Balance ? "Balance" : RuleScope(rule.Scope);
            string when = rule.Kind == SpendRuleKind.Spend ? "over" : "below";
            lines.Add($"{Json.Id(rule.Id)} · {subject} {when} {Text(Money(rule.Threshold))} {Names.Of(rule.Unit)} · {OnOff(rule.Enabled)}");
            return RuleObject(rule);
        });
        return Answer(rows, CommandText.Join(lines));
    }

    private static string RuleScope(SpendScope scope) => scope switch
    {
        SpendScope.EachKey => "each", SpendScope.Key key => "or:" + key.Id, _ => "all"
    };

    internal static JsonObject RuleObject(SpendRule rule) =>
        Obj(("id", Json.Id(rule.Id)), ("enabled", rule.Enabled), ("kind", rule.Kind == SpendRuleKind.CapRemaining ? "cap-remaining" : Names.Of(rule.Kind)),
            ("scope", rule.Kind == SpendRuleKind.Balance ? null : RuleScope(rule.Scope)),
            ("window", rule.Kind == SpendRuleKind.Spend ? Names.Of(rule.Window) : null), ("unit", Names.Of(rule.Unit)),
            ("amount", Money(rule.Threshold)), ("level", rule.Level == AlertLevel.Warning ? "warning" : "critical"));

    public CommandAnswer Settings()
    {
        if (args.Action == "path")
            return Answer(Obj(("path", state.Document["settingsPath"])), (S(state.Document, "settingsPath") ?? "Settings path is unavailable.") + "\n");
        var entries = args.Words.Length > 0 ? [CommandEngine.Setting(args.Words[0], state)] :
            CommandSettings.Entries.Where(entry => entry.Available(state)).ToArray();
        if (args.Action == "get")
        {
            var entry = entries[0];
            var value = entry.Value(state);
            return Answer(Obj((entry.Key, value)), Text(value) + "\n");
        }
        var fields = new JsonObject();
        var lines = new List<string>();
        string? group = null;
        foreach (var entry in entries)
        {
            var value = entry.Value(state);
            string heading = entry.Key[..entry.Key.IndexOf('.')];
            if (heading != group)
            {
                if (group is not null) lines.Add("");
                lines.Add(heading);
                group = heading;
            }
            if (args.Action == "describe")
            {
                string protection = Names.Of(entry.Guard);
                fields[entry.Key] = Obj(("value", value), ("default", entry.Default), ("allowed", entry.Allowed),
                    ("type", entry.Type), ("help", entry.Help), ("protected", protection));
                lines.Add($"{entry.Key} = {Text(value)} (default {Text(entry.Default)}, protected {protection})");
                lines.Add($"  {entry.Help} Allowed: {Text(entry.Allowed)}");
            }
            else
            {
                fields[entry.Key] = Copy(value);
                lines.Add($"{entry.Key} = {Text(value)}" + (JsonNode.DeepEquals(value, entry.Default) ? "" : " *"));
            }
        }
        return Answer(fields, CommandText.Join(lines));
    }
}
