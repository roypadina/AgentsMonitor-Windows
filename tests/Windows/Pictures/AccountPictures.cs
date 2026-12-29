#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class AccountPictures
{
    [Theory]
    [InlineData("settings-accounts")]
    [InlineData("settings-accounts-own-login")]
    [InlineData("sheet-add-claude")]
    [InlineData("sheet-add-claude-running")]
    [InlineData("sheet-add-gemini")]
    [InlineData("sheet-add-gemini-problem")]
    [InlineData("sheet-add-other")]
    [InlineData("sheet-sign-in-again")]
    [InlineData("sheet-sign-in-again-local")]
    [InlineData("sheet-rename")]
    public Task Picture(string name) => WpfHost.Run(() =>
    {
        using var vectors = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", "scenes.json")));
        var picture = vectors.RootElement.GetProperty("pictures").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        using var scene = Scenes.Load(picture.GetProperty("scene").GetString());
        if (picture.GetProperty("view").GetString() == "settings")
        {
            WpfHost.Save(name, () => new PDSettings(SettingsWindow.Pages(scene.Store, scene.Shell), picture.GetProperty("page").GetString()!),
                780, picture.GetProperty("height").GetDouble());
            return;
        }

        picture.TryGetProperty("args", out var args);
        Account ReferenceAccount() => scene.Store.Accounts.Single(a => a.Id == args.GetProperty("accountId").GetGuid());
        switch (picture.GetProperty("sheet").GetString())
        {
            case "addClaude":
                var added = args.GetProperty("added").EnumerateArray().Select(a => a.GetString()!).ToArray();
                var profiles = args.GetProperty("profiles").EnumerateArray().Select(p =>
                {
                    var path = p.GetProperty("path").GetString()!;
                    var email = p.TryGetProperty("email", out var e) ? e.GetString() : null;
                    var status = Enum.Parse<LoginStatus>(p.GetProperty("status").GetString()!, ignoreCase: true);
                    return new AddClaudeAccountSheet.ProfileRow(new ClaudeProfile(path, email), status, added.Contains(path, StringComparer.Ordinal));
                }).ToSeq();
                var running = args.TryGetProperty("running", out var busy) && busy.GetBoolean();
                var page = args.TryGetProperty("url", out var url) ? new Uri(url.GetString()!) : null;
                WpfHost.Save(name, () => AddClaudeAccountSheet.Build(scene.Shell, Nothing, preset: profiles, running: running, page: page), AddClaudeAccountSheet.Width);
                break;
            case "addGemini":
                var problem = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("problem", out var p)
                    ? p.GetString()!.Replace("in Terminal", "in a terminal", StringComparison.Ordinal) : null;
                WpfHost.Save(name, () => AddGeminiAccountSheet.Build(scene.Shell, Nothing, problem), AddGeminiAccountSheet.Width);
                break;
            case "addOther":
                WpfHost.Save(name, () => SignInAgainSheet.Build(scene.Shell, null, Nothing), SignInAgainSheet.Width);
                break;
            case "signInAgain":
                WpfHost.Save(name, () => SignInAgainSheet.Build(scene.Shell, ReferenceAccount(), Nothing), SignInAgainSheet.Width);
                break;
            case "rename":
                WpfHost.Save(name, () => RenameAccountSheet.Build(scene.Shell, ReferenceAccount(), Nothing), RenameAccountSheet.Width);
                break;
            default:
                throw new InvalidDataException($"Unknown account picture: {name}");
        }
    });

    [Theory]
    [InlineData("sheet-export-accounts")]
    [InlineData("sheet-import-accounts")]
    [InlineData("sheet-import-accounts-settings")]
    [InlineData("sheet-accounts-imported")]
    [InlineData("sheet-sign-in-again-first-login")]
    public Task AccountFilePicture(string name) => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var (exported, plan, own) = ImportScene(scene.Shell.Backend.Home.UserHome);
        WpfHost.Save(name, () => name switch
        {
            "sheet-export-accounts" => AccountFileSheets.ExportSheet(exported, Nothing, Nothing),
            "sheet-import-accounts" => AccountFileSheets.ImportSheet(plan, Nothing, _ => { }),
            "sheet-import-accounts-settings" => AccountFileSheets.ImportSheet(plan.WithTakeSettings(true), Nothing, _ => { }),
            "sheet-accounts-imported" => AccountFileSheets.ResultSheet(new(["Studio", "Builds"], ["Studio"],
                ["“Studio” needs a sign-in. Choose Sign In Again…"], true), Nothing, Nothing),
            "sheet-sign-in-again-first-login" => SignInAgainSheet.Build(scene.Shell, own, Nothing),
            _ => throw new ArgumentException(nameof(name)),
        }, name == "sheet-sign-in-again-first-login" ? SignInAgainSheet.Width : AccountFileSheets.Width);
    });

    [Fact]
    public Task LongPreviewScrollsWithReachableButtonsAndNamedSettingsSwitch() => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var home = scene.Shell.Backend.Home.UserHome;
        var accounts = Enumerable.Range(1, 100).Select(n => new Account { Name = $"Profile {n}", Kind = new AccountKind.Remote() });
        var file = AccountFile.Read(AccountFile.Export(accounts, new Settings { PollSeconds = 180 }, home).Bytes);
        var plan = new AccountImportPlan(file, [], new(), home, new Dictionary<string, AccountFile.FolderFact>());
        AccountImportPlan? accepted = null;
        const string title = "Import Accounts";
        var sheet = AccountFileSheets.ImportSheet(plan, Nothing, result => accepted = result);
        PDScreen.MadeUp = new Rect(0, 0, 960, 492);
        try
        {
            var window = AccountSheet.MakeWindow(title, sheet, AccountFileSheets.Width, null);
            window.ShowActivated = false;
            window.Show();
            try
            {
                Assert.Empty(PDScreen.Unreachable(window));
                var scroll = Assert.IsType<ScrollViewer>(sheet.Children[^1]);
                Assert.True(scroll.Focusable);
                Assert.True(scroll.ScrollableHeight > 0);
                var toggle = LiveFocus.Descendants(scroll).OfType<CheckBox>().Single();
                Assert.Equal("Take over the settings too", AutomationProperties.GetName(toggle));
                Assert.Equal(false, toggle.IsChecked);
                toggle.IsChecked = true;
                var import = LiveFocus.Descendants(sheet).OfType<PDButton>().Single(b => AutomationProperties.GetName(b) == "Import");
                Assert.True(import.IsDefault);
                import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(accepted?.TakeSettings);
                Assert.Contains("Seconds between checks changes from 300 to 180.", accepted!.Changes);
            }
            finally { window.Close(); }
        }
        finally { PDScreen.MadeUp = null; }
    });

    private static (AccountFile.Exported Export, AccountImportPlan Plan, Account Own) ImportScene(string home)
    {
        var work = new Account { Name = "Work", Kind = new AccountKind.Local(Path.Combine(home, ".claude")) };
        var own = new Account { Name = "Studio", Kind = new AccountKind.Remote() };
        var codex = new Account { Name = "Builds", Provider = Provider.Codex, Kind = new AccountKind.Local(Path.Combine(home, ".codex-builds")) };
        var other = new Account { Name = "Other Folder", Kind = new AccountKind.Local(Path.Combine(home, ".claude-other")) };
        var outside = new Account { Name = "Custom Folder", Kind = new AccountKind.Local(Path.Combine(home, "profiles", "work")) };
        var gemini = new Account { Name = "Gemini", Provider = Provider.Gemini, Kind = new AccountKind.Local(Path.Combine(home, ".gemini", "antigravity-cli")) };
        var facts = new Dictionary<string, AccountFile.FolderFact>
        {
            [".claude"] = AccountFile.FolderFact.Folder,
            [".codex-builds"] = AccountFile.FolderFact.Missing,
            [".claude-other"] = AccountFile.FolderFact.Folder,
        };
        var exported = AccountFile.Export([work, own, codex, other, gemini, outside], new Settings { PollSeconds = 180 }, home, facts);
        facts[".claude-other"] = AccountFile.FolderFact.Blocked;
        var plan = new AccountImportPlan(AccountFile.Read(exported.Bytes),
            [work with { Name = "Local Work", Placement = Placement.More }, gemini], new(), home, facts);
        return (exported, plan, own);
    }

    private static void Nothing() { }
}
#endif
