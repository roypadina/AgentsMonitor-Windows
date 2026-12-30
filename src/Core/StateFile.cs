using System.Collections.Immutable;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentsMonitor;

internal sealed class StateFile(AppHome home)
{
    private const string AccountsKey = "AgentsMonitor.accounts";
    private const string SettingsKey = "AgentsMonitor.settings";
    private const string OpenRouterKeysKey = "AgentsMonitor.openRouterKeys";
    private const string SpendRulesKey = "AgentsMonitor.spendRules";
    private const string AnthropicKeyPrefsKey = "AgentsMonitor.anthropicKeyPrefs";
    private const string KeyMemoryKey = "AgentsMonitor.keyMemory";
    private const string SpendGroupsKey = "AgentsMonitor.spendGroups";
    private const string AnthropicPeriodKey = "AgentsMonitor.anthropicPeriod";
    private const string ScannedProvidersKey = "AgentsMonitor.scannedProviders";

    internal static readonly JsonElement EmptyApp = JsonSerializer.SerializeToElement(new JsonObject());

    internal sealed record Preferences(
        Seq<Account>? Accounts,
        Settings Settings,
        Seq<OpenRouterKeyConfig> OpenRouterKeys,
        Seq<SpendRule> SpendRules,
        ImmutableDictionary<string, KeyPrefs> AnthropicKeyPrefs,
        Seq<SpendGroup> SpendGroups,
        AnthropicPeriod AnthropicPeriod,
        Seq<string> ScannedProviders,
        JsonElement App)
    {
        internal KeyMemory KeyMemory { get; init; } = new();
    }

    private readonly string statePath = home.File("state.json");
    private readonly string alertsPath = home.File("alerts.json");

    internal Preferences Load()
    {
        var bytes = ReadBytes(statePath);
        var root = bytes is null ? null : Json.Obj(Json.Parse(bytes));
        bool unreadable = bytes is not null && root is null;

        T? Read<T>(string key, Func<JsonNode?, T?> decode) where T : class
        {
            if (root is null || !root.TryGetPropertyValue(key, out var node)) return null;
            var decoded = decode(node);
            unreadable |= decoded is null;
            return decoded;
        }

        Seq<T>? List<T>(JsonNode? node, Func<JsonNode?, T?> decode, bool keepGoodEntries = false) where T : class
        {
            if (node is not JsonArray array) return null;
            var entries = array.Select(decode).OfType<T>().ToSeq();
            if (entries.Count == array.Count) return entries;
            unreadable = true;
            return keepGoodEntries ? entries : null;
        }

        var accounts = Read(AccountsKey, n => List(n, Account.Read, keepGoodEntries: true));
        var settings = Read(SettingsKey, Settings.Read) ?? new();
        var keys = (Read(OpenRouterKeysKey, n => List(n, OpenRouterKeyConfig.Read)) ?? []).DistinctBy(k => k.Id, StringComparer.Ordinal).ToSeq();
        var rules = Read(SpendRulesKey, n => List(n, SpendRule.Read)) ?? [];
        var prefs = Read(AnthropicKeyPrefsKey, ReadPrefs);
        if (prefs is null && root?.ContainsKey(AnthropicKeyPrefsKey) != true &&
            Json.Str(root, "anthropicSpendPinnedKeys") is { } pins)
        {
            prefs = SpendTotals.FromPins(pins).ToImmutableDictionary(StringComparer.Ordinal);
        }
        var memory = Read(KeyMemoryKey, KeyMemory.Read) ?? new KeyMemory { OpenRouterListed = keys.Any(k => k.Source == KeySource.Managed) };
        var groups = Read(SpendGroupsKey, n => List(n, SpendGroup.Read)) ?? [];
        var period = Read(AnthropicPeriodKey, n => Json.Str(n) is "calendar" or "last30Days" ? Json.Str(n) : null);
        var scanned = Read(ScannedProvidersKey, n => List(n, Json.Str)) ?? [];
        var app = Read("app", Json.Obj);

        if (unreadable) KeepCopy(bytes!);
        return new(accounts, settings, keys, rules, prefs ?? ImmutableDictionary<string, KeyPrefs>.Empty, groups,
            period == "calendar" ? AnthropicPeriod.Calendar : AnthropicPeriod.Last30Days,
            scanned, app is null ? EmptyApp : JsonSerializer.SerializeToElement(app)) { KeyMemory = memory };
    }

    /// <summary>What this version can't read, before it is written over. An earlier copy stays: it may hold accounts this one has not.</summary>
    private void KeepCopy(byte[] bytes)
    {
        var path = statePath + ".unreadable";
        for (var i = 2; File.Exists(path); i++)
        {
            if (File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
            path = $"{statePath}.unreadable-{i}";
        }
        WriteBytes(path, bytes);
    }

    private static ImmutableDictionary<string, KeyPrefs>? ReadPrefs(JsonNode? node)
    {
        if (node is not JsonObject fields) return null;
        var prefs = ImmutableDictionary.CreateBuilder<string, KeyPrefs>(StringComparer.Ordinal);
        foreach (var (id, field) in fields)
        {
            if (KeyPrefs.Read(field) is not { } value) return null;
            prefs.Add(id, value);
        }
        return prefs.ToImmutable();
    }

    internal void Write(Preferences values)
    {
        FinishAccountImportBackup();
        WriteBytes(statePath, Encode(values));
    }

    internal static byte[] Encode(Preferences values)
    {
        var prefs = new JsonObject();
        foreach (var (id, value) in values.AnthropicKeyPrefs) prefs.Add(id, value.Write());
        var root = new JsonObject
        {
            [AccountsKey] = new JsonArray(values.Accounts!.Select(a => (JsonNode)a.Write()).ToArray()),
            [SettingsKey] = values.Settings.Write(),
            [OpenRouterKeysKey] = new JsonArray(values.OpenRouterKeys.Select(k => (JsonNode)k.Write()).ToArray()),
            [SpendRulesKey] = new JsonArray(values.SpendRules.Select(r => (JsonNode)r.Write()).ToArray()),
            [AnthropicKeyPrefsKey] = prefs,
            [SpendGroupsKey] = new JsonArray(values.SpendGroups.Select(g => (JsonNode)g.Write()).ToArray()),
            [KeyMemoryKey] = values.KeyMemory.Write(),
            [AnthropicPeriodKey] = values.AnthropicPeriod == AnthropicPeriod.Calendar ? "calendar" : "last30Days",
            [ScannedProvidersKey] = new JsonArray(values.ScannedProviders.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["app"] = JsonNode.Parse(values.App.GetRawText()),
        };
        return Json.Bytes(root);
    }

    // The pending backup is made durable before state is replaced. Promotion may be retried.
    private string pendingImportBackup => home.AccountImportBackup + ".pending";
    private bool pendingImportCommitted;
    private bool removeImportBackup;

    private bool SafeBackup(string path, out bool exists)
    {
        exists = false;
        return AccountFile.SafeItem(Path.GetDirectoryName(path)!, directory: true, out var parent) &&
            (!parent || AccountFile.SafeItem(path, directory: false, out exists));
    }

    internal bool RecoverAccountImport(Preferences saved)
    {
        try
        {
            if (SafeBackup(pendingImportBackup, out var pending) && pending)
            {
                try
                {
                    var backup = AccountImportBackup.Read(File.ReadAllBytes(pendingImportBackup));
                    pendingImportCommitted = backup.MatchesSavedImport(saved.Accounts ?? [], saved.Settings);
                }
                catch (Exception ex) when (ex is AccountFileException or JsonException) { }
                if (pendingImportCommitted) FinishAccountImportBackup();
                else DeleteTemporary(pendingImportBackup);
            }
            return HasAccountImport();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return HasAccountImport(); }
    }

    internal bool HasAccountImport()
    {
        try { return !removeImportBackup && SafeBackup(ReadableImportBackup, out var exists) && exists; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private string ReadableImportBackup => pendingImportCommitted ? pendingImportBackup : home.AccountImportBackup;

    internal AccountImportBackup? TryReadAccountImport()
    {
        try { return ReadAccountImport(); }
        catch (AccountFileException) { return null; }
    }

    internal AccountImportBackup ReadAccountImport()
    {
        try
        {
            var path = ReadableImportBackup;
            if (!SafeBackup(path, out var exists)) throw new AccountFileException(AccountFileError.Backup);
            if (!exists || removeImportBackup) throw new AccountFileException(AccountFileError.NoUndo);
            return AccountImportBackup.Read(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AccountFileException(AccountFileError.Backup);
        }
    }

    internal void WriteAccountImport(byte[] state, byte[]? backup)
    {
        var path = home.AccountImportBackup;
        try
        {
            PrivateBackupFolder(Path.GetDirectoryName(path)!);
            if (!SafeBackup(path, out _) || !SafeBackup(pendingImportBackup, out _))
                throw new AccountFileException(AccountFileError.Backup);
            FinishAccountImportBackup();
            if (pendingImportCommitted || removeImportBackup) throw new AccountFileException(AccountFileError.Backup);
            if (backup is not null) WriteBytes(pendingImportBackup, backup, privateFile: true);
            else if (!HasAccountImport()) throw new AccountFileException(AccountFileError.NoUndo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AccountFileException(AccountFileError.Backup);
        }

        try { WriteBytes(statePath, state); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (backup is not null) DeleteTemporary(pendingImportBackup);
            throw new AccountFileException(AccountFileError.Save);
        }

        pendingImportCommitted = backup is not null;
        removeImportBackup = backup is null;
        FinishAccountImportBackup();
    }

    private void FinishAccountImportBackup()
    {
        try
        {
            if (pendingImportCommitted && SafeBackup(pendingImportBackup, out var pending) && pending &&
                SafeBackup(home.AccountImportBackup, out _))
            {
                File.Move(pendingImportBackup, home.AccountImportBackup, overwrite: true);
                pendingImportCommitted = false;
            }
            if (removeImportBackup && SafeBackup(home.AccountImportBackup, out var exists))
            {
                if (exists) File.Delete(home.AccountImportBackup);
                removeImportBackup = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // State is already on disk; the pending backup stays usable and is recovered at startup.
        }
    }

    private static void PrivateBackupFolder(string path)
    {
        if (!AccountFile.SafeItem(path, directory: true, out var exists))
            throw new AccountFileException(AccountFileError.Backup);
        if (OperatingSystem.IsWindows())
        {
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            using var user = WindowsIdentity.GetCurrent();
            foreach (var who in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                rights.AddAccessRule(new(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var folder = new DirectoryInfo(path);
            if (exists) folder.SetAccessControl(rights);
            else folder.Create(rights);
        }
        else
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(path, owner);
            if ((File.GetUnixFileMode(path) & ~owner) != 0) throw new AccountFileException(AccountFileError.Backup);
        }
    }

    /// <summary>Throws while the file is locked: without its memory every alert would come again.</summary>
    internal JsonNode? LoadAlerts() => ReadBytes(alertsPath) is { } bytes ? Json.Parse(bytes) : null;

    internal void WriteAlerts(JsonObject memory) => WriteBytes(alertsPath, Json.Bytes(memory));

    internal void WriteCommandState(byte[] snapshot)
    {
        var path = home.File(CommandPlace.StateFileName);
        if (!AccountFile.SafeItem(path, directory: false, out _)) throw new IOException("Unsafe command state path.");
        WriteBytes(path, snapshot, privateFile: true);
    }

    private const int Tries = 10;

    internal static byte[]? ReadBytes(string path)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var all = new MemoryStream();
                file.CopyTo(all);
                return all.ToArray();
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (tries < Tries && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }  // a virus scanner, a backup
        }
    }

    internal static void WriteBytes(string path, byte[] bytes, bool privateFile = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (privateFile && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = privateFile && OperatingSystem.IsWindows()
                ? CreatePrivateFile(temporary)
                : new FileStream(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            for (var tries = 1; ; tries++)
            {
                try
                {
                    File.Move(temporary, path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (tries < Tries && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            DeleteTemporary(temporary);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream CreatePrivateFile(string path)
    {
        var rights = new FileSecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var user = WindowsIdentity.GetCurrent();
        foreach (var who in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            rights.AddAccessRule(new(who, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, rights);
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record WriteJob(Action Write, TaskCompletionSource Done);
    private readonly LinkedList<WriteJob> writes = [];
    private LinkedListNode<WriteJob>? pendingState;
    private bool writing;
    internal Task Drain { get; private set; } = Task.CompletedTask;

    internal async Task<T> LoadOnWorker<T>(Func<T> load)
    {
        T loaded = default!;
        await Enqueue(() => loaded = load());
        return loaded;
    }

    // The window thread owns the queue. Only the active job goes to the worker.
    internal Task Enqueue(Action write, bool state = false)
    {
        var done = pendingState is not null && state
            ? pendingState.Value.Done
            : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (state)
        {
            if (pendingState is not null) writes.Remove(pendingState);
            pendingState = writes.AddLast(new WriteJob(write, done));
        }
        else
        {
            writes.AddLast(new WriteJob(write, done));
        }
        if (!writing) Drain = RunWrites();
        return done.Task;
    }

    private async Task RunWrites()
    {
        writing = true;
        while (writes.First is { } next)
        {
            if (next == pendingState) pendingState = null;
            writes.RemoveFirst();
            try
            {
                await Task.Run(next.Value.Write);
                next.Value.Done.SetResult();
            }
            catch (Exception ex)
            {
                next.Value.Done.SetException(ex);
            }
        }
        writing = false;
    }
}
