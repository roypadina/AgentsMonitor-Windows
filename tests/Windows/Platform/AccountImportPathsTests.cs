using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AgentsMonitor.Tests;

public sealed class AccountImportPathsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JunctionsAndBrokenJunctionsAreLeftOut(bool broken)
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var target = Directory.CreateDirectory(Path.Combine(home.UserHome, "target")).FullName;
        var folder = Path.Combine(home.UserHome, ".claude-work");
        await CreateJunction(folder, target);
        if (broken) Directory.Delete(target);

        Assert.True(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(AccountFile.FolderFact.Blocked, AccountFile.ProbeFolder(".claude-work", home.UserHome));

        var account = new Account { Name = "Work", Kind = new AccountKind.Local(folder) };
        var exported = AccountFile.Export([account], new(), home.UserHome);
        Assert.Empty(exported.Included);
        Assert.Contains("can't be shared", Assert.Single(exported.LeftOut));

        var file = AccountFile.Read(AccountFile.Export([account], new(), home.UserHome,
            new Dictionary<string, AccountFile.FolderFact> { [".claude-work"] = AccountFile.FolderFact.Folder }).Bytes);
        var plan = new AccountImportPlan(file, [], new(), home.UserHome, new Dictionary<string, AccountFile.FolderFact>
        {
            [".claude-work"] = AccountFile.ProbeFolder(".claude-work", home.UserHome),
        });
        Assert.False(plan.HasChanges);
        Assert.Contains("can't be opened safely", Assert.Single(plan.LeftOut));
        Directory.Delete(folder);
    }

    [Fact]
    public async Task BackupLookupAndRecoveryRefuseAJunctionBeforeUsingItsFiles()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var target = Directory.CreateDirectory(Path.Combine(home.UserHome, "other")).FullName;
        Directory.CreateDirectory(home.Data);
        var backupDirectory = Path.GetDirectoryName(home.AccountImportBackup)!;
        await CreateJunction(backupDirectory, target);
        try
        {
            var backup = Path.Combine(target, Path.GetFileName(home.AccountImportBackup));
            File.WriteAllText(backup, "{}");
            File.WriteAllText(backup + ".pending", "{}");
            var files = new StateFile(home);
            Assert.False(files.HasAccountImport());
            Assert.False(files.RecoverAccountImport(files.Load()));
            Assert.Equal(AccountFileError.Backup, Assert.Throws<AccountFileException>(() => files.ReadAccountImport()).Error);
            Assert.True(File.Exists(backup + ".pending"));
        }
        finally { Directory.Delete(backupDirectory); }
    }

    internal static async Task CreateJunction(string folder, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /c mklink /J \"{folder}\" \"{target}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var stop = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(stop);
        var error = process.StandardError.ReadToEndAsync(stop);
        await process.WaitForExitAsync(stop);
        Assert.True(process.ExitCode == 0, (await output) + (await error));
    }

    [Fact]
    public void ImportBackupHasPrivateWindowsPermissions()
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        new StateFile(home).WriteAccountImport("{}"u8.ToArray(), "{}"u8.ToArray());
        var directory = new DirectoryInfo(Path.GetDirectoryName(home.AccountImportBackup)!);
        var rights = directory.GetAccessControl();
        Assert.True(rights.AreAccessRulesProtected);
        using var user = WindowsIdentity.GetCurrent();
        var allowed = new HashSet<string> { user.User!.Value, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value };
        var file = new FileInfo(home.AccountImportBackup).GetAccessControl();
        foreach (var acl in new FileSystemSecurity[] { rights, file })
            Assert.True(allowed.SetEquals(acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value)));
    }
}
