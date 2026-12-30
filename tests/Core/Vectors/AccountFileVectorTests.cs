using System.Text.Json.Nodes;
using static AgentsMonitor.Tests.Vectors.Dumps;

namespace AgentsMonitor.Tests.Vectors;

public sealed class AccountFileVectorTests
{
    [Fact]
    public void EveryCase() => VectorFile.Run("account-file", c =>
    {
        if (c.Operation == "read")
        {
            var bytes = Json.Arr(c.In, "bytes") is { } array ? array.Select(n => (byte)Json.Int(n)!.Value).ToArray() :
                c.NOrNull("repeatByte") is { } repeated ? Enumerable.Repeat((byte)repeated, (int)c.N("count")).ToArray() : c.Utf8("text");
            try { _ = AccountFile.Read(bytes); }
            catch (AccountFileException e) { return O(("error", Names.Of(e.Error)), ("sentence", e.Message)); }
            return O(("accepted", true));
        }

        var accounts = Json.Arr(c.In, "accounts")!.Select(a => Account.Read(AccountPaths(a!))!).ToSeq();
        var settings = Settings.Read(c.In["settings"])!;
        // The Swift preview starts with the supplied map, including choices its file writer does not share.
        settings = settings with
        {
            AlertStyles = Json.Obj(c.In["settings"], "alertStyles")!.ToDictionary(p => p.Key, p => Json.Str(p.Value)!),
        };
        var home = Native(c.S("home"));
        var facts = Json.Obj(c.In, "folders")!.ToDictionary(p => p.Key,
            p => Names.Parse<AccountFile.FolderFact>(Json.Str(p.Value))!.Value, StringComparer.Ordinal);
        if (c.Operation == "export")
        {
            var export = AccountFile.Export(accounts, settings, home, facts);
            return O(("text", export.Text), ("included", export.Included), ("leftOut", export.LeftOut),
                ("notInFile", export.NotInFile), ("nameNotice", export.NameNotice));
        }

        var file = AccountFile.Read(c.Utf8("text"));
        var spellings = Json.Obj(c.In, "folderSpellings")?.ToDictionary(p => p.Key, p => Json.Str(p.Value)!, StringComparer.Ordinal);
        var plan = new AccountImportPlan(file, accounts, settings, home, facts,
            Json.Bool(c.In["choices"], "takeSettings") == true, spellings);
        var ids = new Queue<Guid>((Json.Arr(c.In, "generatedIds") ?? []).Select(n => Guid.Parse(Json.Str(n)!)));
        var (list, next, _) = plan.Materialize(c.Operation == "plan" ? ids.Dequeue : null);
        if (c.Operation == "roundTrip") return O(("text", AccountFile.Export(list, next, home, facts).Text));
        Assert.Equal("plan", c.Operation);
        Assert.Empty(ids);
        foreach (var key in new[] { "adds", "changes", "leftOut", "stays" }) WindowsWords.MapSentences(c.Out[key]);
        foreach (var account in Json.Arr(c.Out, "accounts")!) AccountPaths(account!);
        return O(("adds", plan.Adds), ("changes", plan.Changes), ("leftOut", plan.LeftOut), ("stays", plan.Stays),
            ("accounts", A(list, a => a.Write())), ("settings", SettingsFor(next, Json.At(c.Out, "settings"))));
    });

    private static string Native(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    private static JsonNode AccountPaths(JsonNode node)
    {
        if (Json.Obj(Json.Obj(node, "kind"), "local") is { } local)
            local["configDirPath"] = Native(Json.Str(local, "configDirPath")!);
        return node;
    }
}
