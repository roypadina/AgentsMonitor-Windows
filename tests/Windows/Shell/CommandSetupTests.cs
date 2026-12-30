using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentsMonitor.App;
using AgentsMonitor.Platform.Tests;
using Microsoft.Win32;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class CommandSetupTests
{
    [Fact]
    public async Task MadeUpHomeResolvesJunctionsAndRejectsAnEscapingDataFolder()
    {
        using var dirs = new TestDirs();
        string root = dirs.New(), target = dirs.New(), outside = dirs.New();
        string alias = Path.Combine(root, "junction");
        string data = Path.Combine(target, "data");
        await AccountImportPathsTests.CreateJunction(alias, target);
        try
        {
            Assert.Equal(AppHome.Test(target).Data, CommandPlace.Home(alias, false).Data, ignoreCase: true);
            Assert.Throws<ArgumentException>(() => StartOptions.Read([], false, ""));
            Assert.Throws<ArgumentException>(() => StartOptions.Read(["--real-home"], false, alias));
            Assert.Equal(AppHome.Test(target).Data, StartOptions.Read([], true, alias).Home.Data, ignoreCase: true);
            await AccountImportPathsTests.CreateJunction(data, outside);
            try { Assert.Throws<ArgumentException>(() => CommandPlace.Home(alias, false)); }
            finally { Directory.Delete(data); }
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public void SnapshotHasPrivatePermissionsOnWindows()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        new StateFile(home).WriteCommandState("{\"v\":1}"u8.ToArray());
        var acl = new FileInfo(home.File(CommandPlace.StateFileName)).GetAccessControl();
        using var user = WindowsIdentity.GetCurrent();
        var allowed = new HashSet<string> { user.User!.Value, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value };
        Assert.True(acl.AreAccessRulesProtected);
        Assert.True(allowed.SetEquals(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(rule => rule.IdentityReference.Value)));
    }

    [Fact]
    public async Task ExistingPipeCannotBeClaimedAndProbeCannotBlockStart()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        await using var server = new CommandServer(home, _ => Task.FromResult(new CommandAnswer()));
        Assert.ThrowsAny<Exception>(() => new CommandServer(home, _ => Task.FromResult(new CommandAnswer())));

        Directory.CreateDirectory(home.Data);
        var path = home.File(CommandPlace.LockFileName);
        File.WriteAllBytes(path, [0]);
        using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var owner = InstanceLock.TryTake(home);
        Assert.NotNull(owner);
        Assert.False(InstanceLock.IsFree(home));
    }

    [Fact]
    public void UserPathAddsOnceAndRemovesOnlyTheCommandFolder()
    {
        using var dirs = new TestDirs();
        var bin = Path.Combine(dirs.New(), "bin");
        using var isolated = new MadeUpKeys();
        using var key = isolated.Keys.Root.CreateSubKey("Environment");
        const string original = "%Example%\\tools;C:\\example;";
        key.SetValue("Path", original, RegistryValueKind.ExpandString);
        UserPath.Add(bin, isolated.Keys.Root);
        UserPath.Add(bin + "\\", isolated.Keys.Root);
        string? Raw() => key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        Assert.Equal(original + bin + ";", Raw());
        Assert.Equal(RegistryValueKind.ExpandString, key.GetValueKind("Path"));
        UserPath.Remove(bin.ToUpperInvariant(), isolated.Keys.Root);
        Assert.Equal(original, Raw());
        Assert.Equal(RegistryValueKind.ExpandString, key.GetValueKind("Path"));
    }

    [Fact]
    public Task OpenSheetsKeepTheCommandsNameAndRuleState() => WpfHost.Run(async () =>
    {
        using var scene = Scenes.Load("sheets");
        var store = scene.Store;
        var account = store.Accounts[0];
        var total = store.SpendGroups[0];
        var rule = store.SpendRules[0];
        var accountSheet = RenameAccountSheet.Build(scene.Shell, account, () => { });
        var totalSheet = TotalEditSheet.Build(store, total, () => { });
        var ruleSheet = SpendRuleSheet.Build(store, rule, false, () => { });
        // The scene's store is not started, so it takes no commands: the changes a command makes, made here.
        await store.RenameAccount(account.Id, "Changed by command");
        await store.RenameSpendGroup(total.Id, "Changed by command");
        store.SpendRules = store.SpendRules.Select(r => r.Id == rule.Id ? r with { Enabled = !r.Enabled, Threshold = r.Threshold + 10 } : r).ToSeq();
        Press(accountSheet, "Rename");
        Press(totalSheet, "Done");
        Press(ruleSheet, "Save");

        Assert.Equal("Changed by command", store.Accounts[0].Name);
        Assert.Equal("Changed by command", store.SpendGroups.Single(g => g.Id == total.Id).Name);
        var saved = store.SpendRules.Single(r => r.Id == rule.Id);
        Assert.Equal(!rule.Enabled, saved.Enabled);
        Assert.Equal(rule.Threshold + 10, saved.Threshold);

        var removedRuleSheet = SpendRuleSheet.Build(store, saved, false, () => { });
        store.SpendRules = store.SpendRules.Where(r => r.Id != saved.Id).ToSeq();
        Press(removedRuleSheet, "Save");
        Assert.DoesNotContain(store.SpendRules, r => r.Id == rule.Id);
    });

    private static void Press(DependencyObject sheet, string label)
    {
        static IEnumerable<PDButton> Buttons(DependencyObject item) =>
            LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>()
                .SelectMany(child => child is PDButton button ? [button] : Buttons(child));

        var button = Assert.Single(Buttons(sheet), b => AutomationProperties.GetName(b) == label);
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [Fact]
    public void UserPathRemembersItsFolderAndFollowsMoves()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        Directory.CreateDirectory(home.Data);
        var old = dirs.New();
        var next = dirs.New();
        foreach (var bin in new[] { old, next }) File.WriteAllText(Path.Combine(bin, "agents-monitor.exe"), "");
        using var isolated = new MadeUpKeys();
        using var key = isolated.Keys.Root.CreateSubKey("Environment");
        const string original = "%Example%\\tools";
        key.SetValue("Path", original, RegistryValueKind.ExpandString);
        string? Raw() => key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var marker = home.File("command-path-added");
        File.WriteAllText(marker, "");  // legacy marker

        UserPath.Register(home, old, isolated.Keys.Root);
        Assert.Equal(old, File.ReadAllText(marker));
        Assert.Equal(original + ";" + old, Raw());
        key.SetValue("Path", original, RegistryValueKind.ExpandString);
        UserPath.Register(home, old, isolated.Keys.Root);
        Assert.Equal(original, Raw());
        UserPath.Register(home, next, isolated.Keys.Root);
        Assert.Equal(next, File.ReadAllText(marker));
        Assert.Equal(original + ";" + next, Raw());
        UserPath.Register(home, old, isolated.Keys.Root);
        Assert.Equal(original + ";" + old, Raw());

        UserPath.Unregister(home, next, isolated.Keys.Root);
        Assert.Equal(original, Raw());
        Assert.False(File.Exists(marker));
    }
}
