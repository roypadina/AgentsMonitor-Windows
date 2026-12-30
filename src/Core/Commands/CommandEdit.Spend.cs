using System.Globalization;
using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;
using static AgentsMonitor.CommandState;
using static AgentsMonitor.CommandSettings;

namespace AgentsMonitor;

internal sealed partial class CommandEdit
{
    public void Totals(CommandArguments args, Func<Guid> makeId)
    {
        var members = args["keys"] is { } list ? (list.Length == 0 ? [] :
            list.Split(',').Select(token => Ref(CommandEngine.Key(token.Trim(), State))).Distinct().ToArray()) : null;
        bool? collapsed = args["when-collapsed"] is { } raw ? On(raw, "when-collapsed") : null;
        if (args.Action == "add")
        {
            string name = Name(args.Words[0]);
            var id = makeId();
            Unique(State.Totals, id, "total");
            var keys = Arr(members ?? [], member => member);
            State.Totals.Add((JsonNode)Obj(("id", Json.Id(id)), ("name", name), ("members", keys), ("showsWhenCollapsed", collapsed ?? true)));
            Record("totals." + Json.Id(id), null, Obj(("name", PrivateName(name)), ("keys", keys), ("whenCollapsed", collapsed ?? true)));
            return;
        }
        var group = CommandEngine.Match(args.Words[0], State.Totals, "total", Id, g => Json.Str(g, "name"),
            g => PrivateName(Json.Str(g, "name")) ?? "Total");
        string key = "totals." + Id(group);
        if (args.Action == "remove")
        {
            State.Totals.Remove(group);
            Record(key, PrivateName(Json.Str(group, "name")), null, Protection.Yes);
            return;
        }
        if (args["name"] is { } label) Rename(group, key, Name(label), g => PrivateName(Json.Str(g, "name")));
        if (members is not null)
        {
            var old = (JsonArray)group["members"]!;
            var next = Arr(members, member => member);
            Record(key + ".keys", old, next, old.Select(Json.Str).Except(members).Any() ? Protection.Yes : Protection.No);
            group["members"] = next;
        }
        if (collapsed is { } on)
        {
            Record(key + ".whenCollapsed", group["showsWhenCollapsed"], on);
            group["showsWhenCollapsed"] = on;
        }
    }

    public void Rules(CommandArguments args, Func<Guid> makeId)
    {
        if (args.Action == "add")
        {
            var added = Configure(new SpendRule { Id = makeId() }, args);
            Unique(State.Rules, added.Id, "rule");
            State.Rules.Add((JsonNode)added.Write());
            Record("rules." + Json.Id(added.Id), null, CommandReaders.RuleObject(added), Protection.Yes);
            return;
        }
        var row = CommandEngine.Match(args.Words[0], State.Rules, "rule", Id, _ => null, _ => "Rule");
        var rule = SpendRule.Read(row)!;
        string key = "rules." + Id(row);
        switch (args.Action)
        {
            case "edit":
                var updated = Configure(rule, args);
                if (updated != rule)
                {
                    State.Rules[State.Rules.IndexOf(row)] = updated.Write();
                    differences.Add(new(key, CommandReaders.RuleObject(rule), CommandReaders.RuleObject(updated), true));
                }
                break;
            case "enable":
            case "disable":
                bool on = args.Action == "enable";
                Record(key + ".enabled", rule.Enabled, on, Protection.Yes);
                row["enabled"] = on;
                break;
            case "remove":
                State.Rules.Remove(row);
                Record(key, CommandReaders.RuleObject(rule), null, Protection.Yes);
                break;
        }
    }

    private SpendRule Configure(SpendRule rule, CommandArguments args)
    {
        var previous = rule.Kind;
        if (args["kind"] is { } rawKind)
            rule = rule with { Kind = AccountFile.AsciiFold(rawKind) switch
            {
                "spend" => SpendRuleKind.Spend, "cap-remaining" => SpendRuleKind.CapRemaining, "balance" => SpendRuleKind.Balance,
                _ => throw CommandFailure.Invalid("Choose spend, cap-remaining or balance for --kind.")
            } };
        if (args["amount"] is { } rawAmount)
        {
            if (!double.TryParse(rawAmount, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount) || amount <= 0)
                throw CommandFailure.Invalid("Enter a finite amount above 0.");
            rule = rule with { Threshold = amount };
        }
        if (rule.Kind == SpendRuleKind.Balance)
        {
            if (Json.Bool(State.Document, "managementKeySet") != true)
                throw CommandFailure.Invalid("Balance alerts need a management key in Settings › OpenRouter.");
            if (args.Has("scope")) throw CommandFailure.Invalid("Balance alerts do not have a key scope.");
            rule = rule with { Scope = new SpendScope.AllKeys() };
        }
        else if (args["scope"] is { } rawScope)
            rule = rule with { Scope = AccountFile.AsciiFold(rawScope) switch
            {
                "all" => new SpendScope.AllKeys(), "each" => new SpendScope.EachKey(), _ => KeyScope(rawScope)
            } };
        else if (rule.Kind == SpendRuleKind.CapRemaining && previous != rule.Kind && rule.Scope is SpendScope.AllKeys)
            rule = rule with { Scope = new SpendScope.EachKey() };

        if (rule.Kind == SpendRuleKind.CapRemaining && rule.Scope is SpendScope.AllKeys)
            throw CommandFailure.Invalid("A cap alert needs each key or a single key.");
        if (args["window"] is { } rawWindow)
        {
            if (rule.Kind != SpendRuleKind.Spend) throw CommandFailure.Invalid("Only spend alerts have a window.");
            var window = Enum.GetValues<SpendWindow>().Where(w => AccountFile.AsciiFold(Names.Of(w)) == AccountFile.AsciiFold(rawWindow))
                .Cast<SpendWindow?>().FirstOrDefault();
            rule = rule with { Window = window ?? throw CommandFailure.Invalid("Choose lastHour, last24h, utcDay, utcWeek or utcMonth for --window.") };
        }
        if (args["unit"] is { } rawUnit)
        {
            var unit = Names.Parse<SpendUnit>(AccountFile.AsciiFold(rawUnit)) ?? throw CommandFailure.Invalid("Choose usd or percent for --unit.");
            if (unit == SpendUnit.Percent && rule.Kind != SpendRuleKind.CapRemaining)
                throw CommandFailure.Invalid("Only cap alerts can use percent.");
            rule = rule with { Unit = unit };
        }
        else if (rule.Kind != SpendRuleKind.CapRemaining) rule = rule with { Unit = SpendUnit.Usd };
        if (args["level"] is { } rawLevel)
            rule = rule with { Level = AccountFile.AsciiFold(rawLevel) switch
            {
                "warning" => AlertLevel.Warning, "critical" => AlertLevel.Critical,
                _ => throw CommandFailure.Invalid("Choose warning or critical for --level.")
            } };
        return rule;
    }

    private SpendScope KeyScope(string token)
    {
        var key = CommandEngine.Key(token, State);
        if (!IsRouter(key)) throw CommandFailure.Invalid("Spend rules use OpenRouter keys.");
        return new SpendScope.Key(KeyRef.Parse(Ref(key))!.Value.Id);
    }
}
