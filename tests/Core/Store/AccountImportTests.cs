using System.Text.Json.Nodes;

namespace AgentsMonitor.Tests;

public sealed class AccountImportTests
{
    [Fact]
    public Task AppliesAndRestartsThenUndoesOnlyUnchangedFieldsAndUnsignedAccounts() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var store = rig.NewStore();
        var local = new Account
        {
            Name = "Before", Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude")),
            NtfyEnabled = true, NtfyTopicOverride = "fixture-topic",
        };
        var spare = Own("Local only");
        await store.SetAccounts([local, spare], []);
        store.Settings = store.Settings with
        {
            NtfyDefaultTopic = "fixture-default", CommandsMayChangeProtected = true,
            Look = store.Settings.Look with { NumberFollows = Json.Id(local.Id) },
            AlertStyles = new Dictionary<string, string> { ["warning"] = "meter", ["critical"] = "classic" },
        };
        var settings = new Settings
        {
            PollSeconds = 180, Thresholds = new(60, 90), Look = new() { CardGap = 12, NumberFollows = NumberFollow.Worst },
            AlertStyles = new Dictionary<string, string> { ["warning"] = "capsule" },
        };
        Account[] incoming = [local with { Name = "After", Placement = Placement.Hidden, DesktopAlerts = false },
            Own("Signed in later"), Own("No sign-in"), Own("Changed kind"), Own("Unknown login")];
        var plan = await store.PlanAccountImport(FileOf(home, incoming, settings), takeSettings: true);
        var result = await store.ApplyAccountImport(plan);
        Assert.True(result.CanUndo);
        Assert.Equal(incoming.Skip(1).Select(a => a.Name), result.Added);
        Assert.Equal(result.Added, result.NeedsSignIn);
        Assert.Equal(new[] { "After", "Local only" }.Concat(result.Added), store.Accounts.Select(a => a.Name));
        Assert.Equal(local.Id, store.Accounts[0].Id);
        Assert.Equal(local.NtfyTopicOverride, store.Accounts[0].NtfyTopicOverride);
        Assert.Equal("fixture-default", store.Settings.NtfyDefaultTopic);
        Assert.Equal("classic", store.Settings.AlertStyles["critical"]);
        Assert.Equal(180, store.Settings.PollSeconds);
        Assert.True(store.Settings.CommandsMayChangeProtected);
        foreach (var account in store.Accounts.Skip(2))
        {
            Assert.DoesNotContain(incoming, a => a.Id == account.Id);
            Assert.Null(account.LoginEmail);
            Assert.Null(account.NtfyTopicOverride);
            Assert.False(account.NtfyEnabled);
        }
        Assert.NotNull(store.LastRefresh);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(home.AccountImportBackup));
        await store.Stop();

        var restarted = rig.NewStore();
        try
        {
            await restarted.Start();
            restarted.StopPolling();
            Assert.True(restarted.CanUndoAccountImport);
            Assert.True(restarted.Settings.CommandsMayChangeProtected);
            var accounts = restarted.Accounts.ToArray();
            var signedIn = accounts[2];
            await rig.Logins.Store(Login(), signedIn.Id, replacing: false);
            rig.Secrets.Unknown = CredentialStore.SecretName(accounts[5].Id);
            accounts[0] = accounts[0] with { Placement = Placement.More };
            accounts[4] = accounts[4] with { Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude2")) };
            var later = Own("Added later");
            await restarted.SetAccounts([.. accounts, later], []);
            restarted.Settings = restarted.Settings with
            {
                Look = restarted.Settings.Look with { CardGap = 13 },
                Thresholds = restarted.Settings.Thresholds with { Critical = 75 },
            };

            var undo = await restarted.UndoAccountImport();
            Assert.True(restarted.Settings.CommandsMayChangeProtected);
            Assert.Equal(["No sign-in"], undo.Removed);
            Assert.Equal(["Signed in later", "Changed kind", "Unknown login"], undo.Kept);
            Assert.Equal(local with { Placement = Placement.More }, restarted.Accounts[0]);
            Assert.Equal(later, restarted.Accounts.Last());
            Assert.Equal(13, restarted.Settings.Look.CardGap);
            Assert.Equal(Json.Id(local.Id), restarted.Settings.Look.NumberFollows);
            Assert.Equal(new AlertThresholds(60, 75), restarted.Settings.Thresholds);
            Assert.Equal("meter", restarted.Settings.AlertStyles["warning"]);
            Assert.Equal("classic", restarted.Settings.AlertStyles["critical"]);
            Assert.Equal(300, restarted.Settings.PollSeconds);
            Assert.False(restarted.CanUndoAccountImport);
            Assert.False(File.Exists(home.AccountImportBackup));
            Assert.Equal(0, rig.Secrets.Reads);
            Assert.Equal(0, rig.Secrets.Deletes);
            Assert.Equal(true, rig.Secrets.Exists(CredentialStore.SecretName(signedIn.Id)));
        }
        finally { await restarted.Stop(); }
    });

    [Fact]
    public Task UndoIsOfferedOnlyWhileSomethingIsLeft() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var store = rig.NewStore();
        await store.Start();
        store.StopPolling();
        var plan = await store.PlanAccountImport(FileOf(home, [Own("Sample")], new Settings { SoundEnabled = false }), takeSettings: true);
        await store.ApplyAccountImport(plan);
        var backup = File.ReadAllBytes(home.AccountImportBackup);
        Assert.True(store.CanUndoAccountImport);
        await store.SetAccounts([], []);
        Assert.True(store.CanUndoAccountImport);  // the sound
        store.Settings = store.Settings with { SoundEnabled = true };
        Assert.False(store.CanUndoAccountImport);
        store.Settings = store.Settings with { SoundEnabled = false };
        await store.UndoAccountImport();
        Assert.False(store.CanUndoAccountImport);
        await store.Stop();

        // The file could not be deleted: still nothing to undo after a restart.
        File.WriteAllBytes(home.AccountImportBackup, backup);
        var restarted = rig.NewStore();
        try
        {
            await restarted.Start();
            restarted.StopPolling();
            Assert.False(restarted.CanUndoAccountImport);
        }
        finally { await restarted.Stop(); }
    });

    [Fact]
    public Task AStalePreviewOrFailedBackupLeavesTheStoreAlone() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = new StoreRig(home).NewStore();
        try
        {
            var folder = Path.Combine(home.UserHome, ".codex-work");
            var file = FileOf(home, [Own("One"), new Account { Name = "Two", Provider = Provider.Codex, Kind = new AccountKind.Local(folder) }]);
            var plan = await store.PlanAccountImport(file);
            store.Settings = store.Settings with { ProviderColors = false };
            await Refuse(AccountFileError.Stale, () => store.ApplyAccountImport(plan));
            store.Settings = store.Settings with { ProviderColors = true };
            Directory.CreateDirectory(folder);
            await Refuse(AccountFileError.Stale, () => store.ApplyAccountImport(plan));

            Directory.CreateDirectory(home.Data);
            File.WriteAllText(Path.GetDirectoryName(home.AccountImportBackup)!, "occupied");
            var current = await store.PlanAccountImport(file);
            await Refuse(AccountFileError.Backup, () => store.ApplyAccountImport(current));
            Assert.Empty(store.Accounts);
            Assert.Null(store.LastRefresh);
            Assert.False(store.CanUndoAccountImport);
            Assert.False(File.Exists(home.File("state.json")));
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task PreviewBecomesStaleWhenANameChangesItsUnicodeSpelling() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = new StoreRig(home).NewStore();
        try
        {
            var account = Own("Café");
            await store.SetAccounts([account], []);
            var plan = await store.PlanAccountImport(FileOf(home, [Own("New")]));
            await store.SetAccounts([account with { Name = "Cafe\u0301" }], []);
            await Refuse(AccountFileError.Stale, () => store.ApplyAccountImport(plan));
            Assert.False(store.CanUndoAccountImport);
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task FailedSaveLeavesStateAndThePreviousUndoAvailable() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = new StoreRig(home).NewStore();
        var statePath = home.File("state.json");
        var held = home.File("held-state.json");
        try
        {
            var before = Own("Here");
            await store.SetAccounts([before], []);
            var first = await store.PlanAccountImport(FileOf(home, [Own("First")]));
            var initial = File.ReadAllBytes(statePath);
            BlockSave();
            await Refuse(AccountFileError.Save, () => store.ApplyAccountImport(first));
            Assert.Equal([before], store.Accounts);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(home.AccountImportBackup)!));
            Assert.False(store.CanUndoAccountImport);
            RestoreSave(initial);

            await store.ApplyAccountImport(first);
            var original = store.Accounts;
            var originalSettings = store.Settings;
            var bytes = File.ReadAllBytes(statePath);
            var backup = File.ReadAllBytes(home.AccountImportBackup);
            var second = await store.PlanAccountImport(FileOf(home, [Own("Second")], new() { PollSeconds = 180 }), takeSettings: true);
            BlockSave();
            await Refuse(AccountFileError.Save, () => store.ApplyAccountImport(second));
            await Refuse(AccountFileError.Save, () => store.UndoAccountImport());
            Assert.Equal(original, store.Accounts);
            Assert.Equal(originalSettings, store.Settings);
            Assert.Equal(backup, File.ReadAllBytes(home.AccountImportBackup));
            Assert.True(store.CanUndoAccountImport);
            RestoreSave(bytes);

            var undo = await store.UndoAccountImport();
            Assert.Equal(["First"], undo.Removed);
            Assert.Equal([before], store.Accounts);
        }
        finally { await store.Stop(); }

        void BlockSave()
        {
            File.Move(statePath, held);
            Directory.CreateDirectory(statePath);
        }

        void RestoreSave(byte[] expected)
        {
            Assert.Equal(expected, File.ReadAllBytes(held));
            Assert.Empty(Directory.EnumerateFileSystemEntries(statePath));
            Directory.Delete(statePath);
            File.Move(held, statePath);
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task RestartPromotesOnlyTheBackupWhoseStateWasSaved(bool settingsOnly, bool stateWasSaved) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var store = rig.NewStore();
        await store.ApplyAccountImport(await store.PlanAccountImport(FileOf(home, [Own("First")])));
        var pending = await store.PlanAccountImport(FileOf(home, settingsOnly ? [] : [Own("Second")],
            store.Settings with { PollSeconds = 60 }), takeSettings: settingsOnly);
        var (accounts, settings, added) = pending.Materialize();
        var backupPath = home.AccountImportBackup + ".pending";
        await store.Stop();

        // These are the only possible states of the two files when a process ends before promotion.
        File.WriteAllBytes(backupPath, pending.Backup(added).Encode());
        if (stateWasSaved)
        {
            var files = new StateFile(home);
            files.Write(files.Load() with { Accounts = accounts, Settings = settings });
        }

        var restarted = rig.NewStore();
        try
        {
            await restarted.Start();
            restarted.StopPolling();
            Assert.True(restarted.CanUndoAccountImport);
            Assert.False(File.Exists(backupPath));
            var undone = await restarted.UndoAccountImport();
            Assert.Equal(stateWasSaved ? (settingsOnly ? [] : new[] { "Second" }) : ["First"], undone.Removed);
            Assert.Equal(300, restarted.Settings.PollSeconds);
            Assert.Equal(stateWasSaved ? ["First"] : [], restarted.Accounts.Select(a => a.Name));
        }
        finally { await restarted.Stop(); }
    });

    [Fact]
    public Task StopDrainsASettingsSaveWaitingForImportPublication() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = new StoreRig(home).NewStore();
        var preview = await store.PlanAccountImport(FileOf(home, [Own("Imported")]));
        using var release = new ManualResetEventSlim();
        var queued = Files(store).Enqueue(() => release.Wait(TimeSpan.FromSeconds(10)));
        var apply = store.ApplyAccountImport(preview);
        store.Settings = store.Settings with { SoundEnabled = false };
        var save = store.Save();
        var stop = store.Stop();
        try
        {
            Assert.False(save.IsCompleted);
            Assert.False(stop.IsCompleted);
        }
        finally { release.Set(); }
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(save.IsCompletedSuccessfully);
        var disk = new StateFile(home).Load();
        Assert.False(disk.Settings.SoundEnabled);
        Assert.Equal("Imported", Assert.Single(disk.Accounts!).Name);
        await Task.WhenAll(apply, queued);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StoppingDuringUndoPreservesTheBackupAndReleasesAnyReservation(bool checkingLogin) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var store = rig.NewStore();
        await store.ApplyAccountImport(await store.PlanAccountImport(FileOf(home, [Own("Imported")])));
        var imported = Assert.Single(store.Accounts);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        if (checkingLogin)
            rig.Credentials.AfterReserve = async () => { entered.SetResult(); await resume.Task; };
        var blocked = checkingLogin ? Task.CompletedTask : Files(store).Enqueue(() => release.Wait(TimeSpan.FromSeconds(10)));
        var undo = store.UndoAccountImport();
        try
        {
            if (checkingLogin) await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stop = store.Stop();
            release.Set();
            await stop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.Set();
            resume.TrySetResult();
        }
        await Refuse(AccountFileError.Save, () => undo);
        await blocked;
        Assert.True(store.CanUndoAccountImport);
        Assert.Equal(imported, Assert.Single(new StateFile(home).Load().Accounts!));
        Assert.True(File.Exists(home.AccountImportBackup));
        await rig.Logins.Store(Login(), imported.Id, replacing: false);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ImportKeepsAConcurrentMatchingAddition(bool gemini) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var store = new StoreRig(home).NewStore(cancellation => Task.FromResult<GeminiResult>(GeminiFault.SignedOut));
        var incoming = new Account
        {
            Name = "Imported", Provider = gemini ? Provider.Gemini : Provider.Claude,
            Kind = gemini ? ClaudeProfiles.GeminiKind(home.UserHome) : new AccountKind.Local(Path.Combine(home.UserHome, ".claude-work")),
        };
        var local = incoming with { Id = Guid.NewGuid(), Name = "Here" };
        var plan = await store.PlanAccountImport(FileOf(home, [incoming]));
        using var release = new ManualResetEventSlim();
        var queued = Files(store).Enqueue(() => release.Wait(TimeSpan.FromSeconds(10)));
        var import = store.ApplyAccountImport(plan);
        var save = store.SetAccounts([local], []);
        release.Set();
        try
        {
            await Task.WhenAll(import, save, queued).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty((await import).Added);
            Assert.Empty((await import).NeedsSignIn);
            Assert.Equal(local, Assert.Single(store.Accounts));
            Assert.Equal(local, Assert.Single(new StateFile(home).Load().Accounts!));
            Assert.False(store.CanUndoAccountImport);  // nothing of this import is in the list
            Assert.Equal(local, Assert.Single(store.Accounts));
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task ChangingTheIntervalPollsOnceThenUsesTheNewTimer() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var store = rig.NewStore();
        try
        {
            var existing = Own("Existing");
            await store.SetAccounts([existing], []);
            await store.Refresh(force: true);
            store.StartPolling();
            var checks = rig.Credentials.Checks.GetValueOrDefault(existing.Id);
            var plan = await store.PlanAccountImport(FileOf(home, [Own("Incoming")],
                new Settings { PollSeconds = 60 }), takeSettings: true);
            await store.ApplyAccountImport(plan);
            Assert.Equal(checks + 1, rig.Credentials.Checks[existing.Id]);
            rig.Clock.Advance(TimeSpan.FromSeconds(60));
            for (var i = 0; i < 1000 && rig.Credentials.Checks[existing.Id] == checks + 1; i++)
                await Task.Delay(1);
            Assert.Equal(checks + 2, rig.Credentials.Checks[existing.Id]);
        }
        finally { await store.Stop(); }
    });

    [Fact]
    public Task AnImportedGeminiCheckDoesNotDelayTheResultPastTwentySeconds() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var rig = new StoreRig(home);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var login = new TaskCompletionSource<GeminiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = rig.NewStore(stop =>
        {
            entered.SetResult();
            return login.Task.WaitAsync(stop);
        });
        try
        {
            var account = new Account { Name = "Gemini", Provider = Provider.Gemini, Kind = ClaudeProfiles.GeminiKind(home.UserHome) };
            var plan = await store.PlanAccountImport(FileOf(home, [account]));
            var importing = store.ApplyAccountImport(plan);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            rig.Clock.Advance(TimeSpan.FromSeconds(19));
            Assert.False(importing.IsCompleted);
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            var result = await importing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(result.NeedsSignIn);
            Assert.Equal(["“Gemini” was not checked."], result.Sentences);
            Assert.False(login.Task.IsCompleted);
        }
        finally { await store.Stop(); }
    });

    private static StateFile Files(AppStore store) => (StateFile)typeof(AppStore)
        .GetField("files", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(store)!;

    [Fact]
    public async Task ReservationsKeepLateSignInsFromReachingRemovedIds()
    {
        using var dirs = new TestDirs();
        var rig = new StoreRig(dirs.Home());
        var removed = Guid.NewGuid();
        var retained = Guid.NewGuid();
        var reserved = await rig.Logins.ReserveUnsignedForAccountUndo([removed, retained]);
        Assert.True(reserved.SetEquals([removed, retained]));
        var blocked = await Assert.ThrowsAsync<CredentialException>(() => rig.Logins.Store(Login(), removed, replacing: false));
        Assert.Equal(CredentialFault.NotFound, blocked.Fault);
        rig.Logins.FinishAccountUndo(reserved, new HashSet<Guid> { removed });
        await Assert.ThrowsAsync<CredentialException>(() => rig.Logins.Store(Login(), removed, replacing: false));
        await rig.Logins.Store(Login(), retained, replacing: false);
        Assert.Equal(0, rig.Secrets.Reads);
    }

    private static Account Own(string name) => new() { Name = name, Kind = new AccountKind.Remote() };

    private static JsonObject Login() => new()
    {
        ["claudeAiOauth"] = new JsonObject { ["accessToken"] = "fixture-access", ["refreshToken"] = "fixture-refresh" },
    };

    private static AccountFile FileOf(AppHome home, Account[] accounts, Settings? settings = null) =>
        AccountFile.Read(AccountFile.Export(accounts, settings ?? new(), home.UserHome).Bytes);

    private static async Task Refuse(AccountFileError kind, Func<Task> run) =>
        Assert.Equal(kind, (await Assert.ThrowsAsync<AccountFileException>(run)).Error);

    private sealed class StoreRig
    {
        private readonly AppHome home;
        public TestClock Clock { get; } = new(new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        public ObservedSecrets Secrets { get; } = new();
        public CredentialStore Logins { get; }
        public UndoCredentials Credentials { get; }

        public StoreRig(AppHome home)
        {
            this.home = home;
            Logins = new(new(home, new LoginFiles(home, Clock), Clock), Secrets, Endpoints.Real, Clock);
            Credentials = new UndoCredentials(Logins);
        }

        public AppStore NewStore(Func<CancellationToken, Task<GeminiResult>>? gemini = null) =>
            new(home, new KitStore(new Dictionary<Guid, UsageSnapshot?>(), gemini), Credentials,
                new MemorySecrets(), Clock, () => [], _ => null) { Loaded = true };
    }

    // Polling returns signed out without a server. The store uses the real credential policy for undo.
    private sealed class UndoCredentials(CredentialStore logins) : ICredentials
    {
        public System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Checks { get; } = new();
        public Func<Task>? AfterReserve { get; set; }

        public Task<Credential> For(Account account, bool after401, CancellationToken stop)
        {
            Checks.AddOrUpdate(account.Id, 1, (_, count) => count + 1);
            return Task.FromException<Credential>(new CredentialException(CredentialFault.NotFound));
        }

        public async Task<IReadOnlySet<Guid>> ReserveUnsignedForAccountUndo(IEnumerable<Guid> ids)
        {
            var reserved = await logins.ReserveUnsignedForAccountUndo(ids);
            if (AfterReserve is { } pause) await pause();
            return reserved;
        }

        public void FinishAccountUndo(IReadOnlySet<Guid> reserved, IReadOnlySet<Guid> removed) => logins.FinishAccountUndo(reserved, removed);
    }

    private sealed class ObservedSecrets : ISecretStore
    {
        private readonly MemorySecrets saved = new();
        public string? Unknown { get; set; }
        public int Reads { get; private set; }
        public int Deletes { get; private set; }
        public bool? Exists(string name) => name == Unknown ? null : saved.Exists(name);
        public byte[] Read(string name) { Reads++; return saved.Read(name); }
        public void Write(string name, ReadOnlySpan<byte> secret) => saved.Write(name, secret);
        public bool Delete(string name) { Deletes++; return saved.Delete(name); }
    }
}
