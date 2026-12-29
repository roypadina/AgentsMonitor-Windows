using System.Text.Json.Nodes;

namespace AgentsMonitor.Tests;

public sealed class AccountFileTests
{
    [Fact]
    public void WalkEveryStoredStringForLeaks()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home().UserHome;
        var account = new Account
        {
            Name = "Work", Kind = new AccountKind.Local(Path.Combine(home, ".claude")),
            NtfyEnabled = true, NtfyTopicOverride = "fixture-topic", LoginEmail = "fixture@example.invalid",
        };
        var settings = new Settings
        {
            AlertStyles = new Dictionary<string, string> { ["warning"] = "capsule" },
            OpenRouter = new() { NtfyTopicOverride = "fixture-router-topic" },
        };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var attempted = 0;
        void Inject(JsonObject source, Func<JsonObject, AccountFile.Exported?> export)
        {
            void Walk(JsonNode? node, string path, Action<JsonNode?> assign)
            {
                switch (node)
                {
                    case JsonValue v when v.TryGetValue<string>(out var original):
                        visited.Add(path);
                        int id = ++attempted;
                        foreach (var marker in new[] { $"fixture-{id}@example.invalid", $"sk-fixture-{id}",
                            $"/fixture-{id}/private", $"fixture-topic-{id}-" + new string('x', 32) })
                        {
                            assign(JsonValue.Create(marker));
                            if (export(source) is not { } output) continue;  // UUIDs and enums can reject the patch
                            Assert.DoesNotContain(marker, output.Text);
                            Assert.All(output.Included.Concat(output.LeftOut), line => Assert.DoesNotContain(marker, line));
                        }
                        assign(JsonValue.Create(original));
                        break;
                    case JsonObject obj:
                        foreach (var (key, value) in obj.ToArray()) Walk(value, path + "." + key, patch => obj[key] = patch);
                        break;
                    case JsonArray array:
                        for (int i = 0; i < array.Count; i++) Walk(array[i], $"{path}[{i}]", patch => array[i] = patch);
                        break;
                }
            }
            Walk(source, "", _ => { });
        }

        Inject(account.Write(), data => Account.Read(data) is { } patched ? AccountFile.Export([patched], settings, home) : null);
        Inject(settings.Write(), data => Settings.Read(data) is { } patched ? AccountFile.Export([account], patched, home) : null);
        Assert.True(attempted > 20);
        foreach (var path in new[] { ".ntfyTopicOverride", ".loginEmail", ".kind.local.configDirPath", ".openRouter.ntfyTopicOverride",
            ".ntfyDefaultTopic", ".ntfyServer", ".look.numberFollows", ".alertStyles.warning" })
            Assert.Contains(path, visited);
    }

    [Fact]
    public void FolderGrammarAndNameRules()
    {
        foreach (var bad in new[] { "..", ".claude-..", ".claude-x.", ".claude-x/y", ".claude-x\\y", ".claude-C:",
            "CON", "COM1", ".claude-mcp-store", ".CLAUDE-MCP-STORE", ".claude-😀", ".claude-json." })
            Assert.False(AccountFile.ValidFolder(bad, Provider.Claude), bad);
        foreach (var good in new[] { ".claude", ".claude2", ".claude-Al_1.a", ".Claude-work" })
        {
            Assert.True(AccountFile.ValidFolder(good, Provider.Claude), good);
            Assert.False(AccountFile.ValidFolder(good, Provider.Codex), good);
        }

        foreach (var bad in new[] { "", "id@example.invalid", "a/b", "a\\b", "a://b", "SK-fixture", "line\nfeed", "\u0085",
            new string('a', 32), string.Concat(Enumerable.Repeat("x ", 33)), "\ud800" })
            Assert.False(AccountFile.SafeName(bad), bad);
        Assert.True(AccountFile.SafeName("Work \"A\" 😀"));
        Assert.NotEqual(AccountFile.AsciiFold("É"), AccountFile.AsciiFold("é"));
        Assert.NotEqual(AccountFile.AsciiFold("é"), AccountFile.AsciiFold("e\u0301"));

        const string wsl = @"\\wsl.localhost\Fixture\home\test";
        Assert.Null(AccountFile.PortableFolder(wsl + @"\.claude", Provider.Claude, wsl));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".claude", wsl));
    }

    [Fact]
    public void LooksUpTheSpellingOfExistingFolders()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home().UserHome;
        Directory.CreateDirectory(Path.Combine(home, ".Claude-desk"));
        var (facts, spellings) = AccountFile.InspectFolders([".claude-Desk", ".codex-free"], home);
        Assert.Equal(AccountFile.FolderFact.Folder, facts[".claude-Desk"]);
        Assert.Equal(".Claude-desk", spellings[".claude-Desk"]);
        Assert.Equal(AccountFile.FolderFact.Missing, facts[".codex-free"]);
    }

    [Fact]
    public void ExportOmitsIntervalsOutsideThePicker()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home().UserHome;
        var export = AccountFile.Export([], new Settings { PollSeconds = 125 }, home);
        Assert.DoesNotContain("\"pollSeconds\"", export.Text);
        var file = AccountFile.Read(export.Bytes);
        var settings = new Settings { PollSeconds = 60 };
        var plan = new AccountImportPlan(file, [], settings, home, new Dictionary<string, AccountFile.FolderFact>(), takeSettings: true);
        Assert.False(plan.HasChanges);
        Assert.Equal(60, plan.Materialize().Settings.PollSeconds);
    }

    [Fact]
    public void BoundedReadAndFolderTypes()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home().UserHome;
        var plain = Path.Combine(home, ".claude");
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(home, ".codex-file"), "fixture");
        Directory.CreateDirectory(Path.Combine(home, ".claude-wrong", ".credentials.json"));
        Assert.Equal(AccountFile.FolderFact.Folder, AccountFile.ProbeFolder(".claude", home));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".codex-file", home));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".claude-wrong", home));
        Assert.Equal(AccountFile.FolderFact.Missing, AccountFile.ProbeFolder(".codex-free", home));

        var file = Path.Combine(home, "accounts.json");
        Assert.Equal(AccountFileError.Unreadable, Assert.Throws<AccountFileException>(() => AccountFile.Read(file)).Error);
        Assert.Equal(AccountFileError.Unreadable, Assert.Throws<AccountFileException>(() => AccountFile.Read(plain)).Error);
        File.WriteAllBytes(file, new byte[AccountFile.MaxBytes + 1]);
        Assert.Equal(AccountFileError.TooLarge, Assert.Throws<AccountFileException>(() => AccountFile.Read(file)).Error);
        var exported = AccountFile.Export([], new(), home);
        exported.Write(file);
        Assert.Equal(exported.Bytes, File.ReadAllBytes(file));
        Assert.Empty(AccountFile.Read(file).Accounts);
    }

    [Fact]
    public void ProfileAndLoginFileLinksAreBlocked()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Directory links are covered by junction tests on Windows.");
        using var dirs = new TestDirs();
        var home = dirs.Home().UserHome;
        var plain = Path.Combine(home, ".claude");
        Directory.CreateDirectory(plain);
        Directory.CreateSymbolicLink(Path.Combine(home, ".claude-link"), plain);
        Directory.CreateSymbolicLink(Path.Combine(home, ".codex-dangling"), Path.Combine(home, "absent"));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".claude-link", home));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".codex-dangling", home));
        File.CreateSymbolicLink(Path.Combine(plain, ".claude.json"), Path.Combine(home, "absent"));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".claude", home));
    }
}
