using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AgentsMonitor;

/// <summary>A preview can be rebuilt when its choices change. It assigns no IDs and makes no changes.</summary>
public sealed class AccountImportPlan
{
    public const string UndoQuestion = "Added accounts are removed from the list unless Agents Monitor keeps their sign-in or their account kind changed. Folders and the sign-ins for Claude Code, Codex, and Google stay on this computer. Settings go back where they still match the import.";

    public bool TakeSettings { get; }
    public Seq<string> Adds { get; }
    public Seq<string> Changes { get; }
    public Seq<string> LeftOut { get; }
    public Seq<string> Stays { get; }
    public bool HasChanges => Adds.Count != 0 || Changes.Count != 0;

    internal Seq<Account> OriginalAccounts { get; }
    internal Settings OriginalSettings { get; }
    internal string Home { get; }
    internal IReadOnlyDictionary<string, AccountFile.FolderFact> FolderFacts { get; }
    internal IReadOnlyDictionary<string, string> FolderSpellings { get; }
    private readonly AccountFile file;
    private readonly List<(AccountFile.Entry Entry, string Name)> additions = [];
    private readonly List<AccountImportBackup.Edit> edits = [];
    private readonly List<AccountImportBackup.SettingEdit> settingEdits = [];

    internal IReadOnlyList<(AccountFile.Entry Entry, string Name)> Additions => additions;
    internal IReadOnlyList<AccountImportBackup.Edit> AccountChanges => edits;
    internal IReadOnlyList<AccountImportBackup.SettingEdit> SettingChanges => settingEdits;

    public AccountImportPlan(AccountFile file, Seq<Account> accounts, Settings settings, string home,
        IReadOnlyDictionary<string, AccountFile.FolderFact> folderFacts, bool takeSettings = false,
        IReadOnlyDictionary<string, string>? folderSpellings = null)
    {
        this.file = file;
        TakeSettings = takeSettings;
        OriginalAccounts = accounts;
        OriginalSettings = settings;
        Home = home;
        FolderFacts = new Dictionary<string, AccountFile.FolderFact>(folderFacts, StringComparer.Ordinal);
        FolderSpellings = new Dictionary<string, string>(folderSpellings ?? new Dictionary<string, string>(), StringComparer.Ordinal);

        var adds = new List<string>();
        var changes = new List<string>();
        var leftOut = new List<string>();
        var stays = new List<string>();
        var namesHere = accounts.ToLookup(a => AccountFile.AsciiFold(a.Name), StringComparer.Ordinal);
        var usedNames = namesHere.Select(g => g.Key).Concat(file.Accounts.Select(e => e.Name).OfType<string>().Select(AccountFile.AsciiFold))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in file.Accounts)
        {
            var label = entry.Name ?? entry.Folder ?? entry.Provider.DisplayName();
            AccountFile.FolderFact? fact = entry.Folder is { } folder
                ? FolderFacts.GetValueOrDefault(folder, AccountFile.FolderFact.Blocked) : null;
            if (fact == AccountFile.FolderFact.Blocked)
            {
                leftOut.Add($"“{label}” uses a folder that can't be opened safely. Check the folder and import again.");
                continue;
            }

            bool Matches(Account account)
            {
                if (account.Provider != entry.Provider) return false;
                if (entry.Provider == Provider.Gemini) return true;
                if (entry.Folder is { } path && account.LocalPath is { } local)
                    return AccountFile.PortableFolder(local, account.Provider, home) is { } portable &&
                        AccountFile.AsciiFold(portable) == AccountFile.AsciiFold(path);
                return entry.OwnLogin && account.Kind is AccountKind.Remote && entry.Name is { } text &&
                    namesHere[AccountFile.AsciiFold(text)].Count() == 1 &&
                    AccountFile.AsciiFold(account.Name) == AccountFile.AsciiFold(text);
            }

            var matches = accounts.Where(Matches).Take(2).ToArray();
            if (matches.Length > 1)
            {
                leftOut.Add($"“{label}” matches more than one account here. Keep one matching account and import again.");
                continue;
            }
            if (matches.Length == 1)
            {
                var account = matches[0];
                var edit = AccountImportBackup.Edit.For(account, entry);
                if (takeSettings && !edit.IsEmpty)
                {
                    edits.Add(edit);
                    changes.AddRange(edit.Sentences(account.Name));
                }
                else stays.Add($"“{account.Name}” stays as it is.");
                continue;
            }

            var name = entry.Name ?? FreeName(entry.Provider, usedNames);
            var actual = entry;
            if (fact == AccountFile.FolderFact.Folder && entry.Folder is { } advertised &&
                FolderSpellings.TryGetValue(advertised, out var spelling) &&
                AccountFile.AsciiFold(spelling) == AccountFile.AsciiFold(advertised))
                actual = entry with { Folder = spelling };
            additions.Add((actual, name));
            adds.Add(actual switch
            {
                { OwnLogin: true } => $"Add “{name}”. Use Sign In Again… to sign in.",
                { Provider: Provider.Gemini } => $"Add “{name}”. The app runs Google's tool to check its usage.",
                _ when fact == AccountFile.FolderFact.Folder => $"Add “{name}” from {actual.Folder}. Check that it has the right sign-in.",
                _ => $"Add “{name}” for {actual.Folder}. Set up the profile there to sign in.",
            });
        }

        if (takeSettings)
        {
            foreach (var field in AccountFileSetting.Fields)
            {
                var old = field.Get(settings);
                if (!file.Settings.TryGetValue(field.Key, out var value) || old == value) continue;
                var edit = new AccountImportBackup.SettingEdit(field.Key, old, value);
                settingEdits.Add(edit);
                changes.Add(edit.Sentence(field));
            }
        }

        (Adds, Changes, LeftOut, Stays) = (adds.ToSeq(), changes.ToSeq(), leftOut.ToSeq(), stays.ToSeq());
    }

    public AccountImportPlan WithTakeSettings(bool takeSettings) => takeSettings == TakeSettings ? this :
        new(file, OriginalAccounts, OriginalSettings, Home, FolderFacts, takeSettings, FolderSpellings);

    private static string FreeName(Provider provider, HashSet<string> used)
    {
        if (provider == Provider.Gemini && used.Add("gemini")) return "Gemini";
        for (int number = 1; ; number++)
        {
            var name = FormattableString.Invariant($"{provider.DisplayName()} {number}");
            if (used.Add(AccountFile.AsciiFold(name))) return name;
        }
    }

    internal (Seq<Account> Accounts, Settings Settings, Seq<Account> Added) Materialize(Func<Guid>? id = null)
    {
        var added = additions.Select(a => new Account
        {
            Id = (id ?? Guid.NewGuid)(),
            Name = a.Name,
            Provider = a.Entry.Provider,
            Kind = a.Entry.Provider == Provider.Gemini ? ClaudeProfiles.GeminiKind(Home) :
                a.Entry.Folder is { } folder ? new AccountKind.Local(Path.Combine(Home, folder)) : new AccountKind.Remote(),
            Placement = a.Entry.Placement,
            DesktopAlerts = a.Entry.DesktopAlerts,
        }).ToSeq();
        var byId = edits.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var accounts = OriginalAccounts.Select(a => byId.TryGetValue(Json.Id(a.Id), out var edit) ? edit.Apply(a) : a);
        var settings = OriginalSettings;
        foreach (var (field, edit) in AccountImportBackup.KnownSettings(settingEdits))
            settings = field.Set(settings, edit.New);
        return (accounts.Concat(added).ToSeq(), settings, added);
    }

    internal AccountImportBackup Backup(Seq<Account> added) => new(1,
        added.Select(AccountImportBackup.Added.For).ToArray(), edits.ToArray(), settingEdits.ToArray());
}

public sealed record AccountImportResult(Seq<string> Added, Seq<string> NeedsSignIn, Seq<string> Sentences, bool CanUndo);
public sealed record AccountImportUndoResult(Seq<string> Removed, Seq<string> Kept, Seq<string> Sentences);

internal sealed record AccountImportBackup(int Version, AccountImportBackup.Added[] AddedAccounts, AccountImportBackup.Edit[] Accounts,
    AccountImportBackup.SettingEdit[] Settings)
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<Placement>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    [JsonPropertyName("added")]
    public Added[] AddedAccounts { get; init; } = AddedAccounts;

    internal sealed record Change<T>(T Old, T New);

    internal sealed record Added(string Id, JsonObject Kind, string Provider)
    {
        internal static Added For(Account a) => new(Json.Id(a.Id), (JsonObject)a.Write()["kind"]!.DeepClone(), a.Provider.Stored());

        internal bool SameLogin(Account account) => Id == Json.Id(account.Id) && Provider == account.Provider.Stored() &&
            account.LoginEmail is null && JsonNode.DeepEquals(Kind, account.Write()["kind"]);
    }

    internal sealed record Edit(string Id, Change<string>? Name, Change<Placement>? Placement, Change<bool>? DesktopAlerts)
    {
        internal static Edit For(Account account, AccountFile.Entry entry) => new(Json.Id(account.Id),
            entry.Name is { } name && name != account.Name ? new(account.Name, name) : null,
            entry.Placement != account.Placement ? new(account.Placement, entry.Placement) : null,
            entry.DesktopAlerts != account.DesktopAlerts ? new(account.DesktopAlerts, entry.DesktopAlerts) : null);

        internal bool IsEmpty => Name is null && Placement is null && DesktopAlerts is null;

        internal IEnumerable<string> Sentences(string label)
        {
            if (Name is { } name) yield return $"Rename “{name.Old}” to “{name.New}”.";
            if (Placement is { } p) yield return $"“{label}” placement changes from {p.Old.Label()} to {p.New.Label()}.";
            if (DesktopAlerts is { } a) yield return $"“{label}” desktop alerts change from {Shown(a.Old)} to {Shown(a.New)}.";
            static string Shown(bool on) => on ? "On" : "Off";
        }

        internal Account Apply(Account a) => a with
        {
            Name = Name?.New ?? a.Name,
            Placement = Placement?.New ?? a.Placement,
            DesktopAlerts = DesktopAlerts?.New ?? a.DesktopAlerts,
        };

        internal Account Undo(Account a) => a with
        {
            Name = Name is { } n && a.Name == n.New ? n.Old : a.Name,
            Placement = Placement is { } p && a.Placement == p.New ? p.Old : a.Placement,
            DesktopAlerts = DesktopAlerts is { } d && a.DesktopAlerts == d.New ? d.Old : a.DesktopAlerts,
        };
    }

    internal sealed record SettingEdit(string Key, string? Old, string New)
    {
        internal string Label(AccountFileSetting field) => Key switch
        {
            "pollSeconds" => "Seconds between checks",
            "thresholds.warning" => "Warning threshold",
            "thresholds.critical" => "Critical threshold",
            "menuBarShowSpend" => "Show extra usage spent",
            "look.numberFollows" => "Account the number follows",
            "newKeys.placement" => "Where new API keys show",
            "newKeys.counted" => "New API keys in the Total",
            "alertStyles.warning" => "Warning pop-up style",
            "alertStyles.critical" => "Critical pop-up style",
            _ => Words(field.Name),
        };

        private static string Words(string name)
        {
            if (name.StartsWith("popover", StringComparison.Ordinal)) name = "panel" + name["popover".Length..];
            var spaced = string.Concat(name.Select(c => char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));
            return char.ToUpperInvariant(spaced[0]) + spaced[1..];
        }

        internal string Sentence(AccountFileSetting field)
        {
            string Shown(string? value) => Key switch
            {
                "look.numberFollows" => value switch
                {
                    NumberFollow.MostRoom => "Most room",
                    NumberFollow.Worst => "Worst account",
                    NumberFollow.Local => "Local Claude account",
                    _ => "A chosen account",
                },
                "newKeys.placement" => Placements.Parse(value) switch
                {
                    Placement.Hidden => "Nowhere",
                    Placement.Popover => "The open and the collapsed list",
                    Placement.MenuBar => "Everywhere",
                    _ => "The open list",
                },
                _ when field.Group == "alertStyles" && !AccountFileSetting.PortableStyle(value) => "Default",
                _ => value switch { "true" => "On", "false" => "Off", _ => value ?? "Default" },
            };
            return $"{Label(field)} changes from {Shown(Old)} to {Shown(New)}.";
        }
    }

    internal static IEnumerable<(AccountFileSetting Field, SettingEdit Edit)> KnownSettings(IEnumerable<SettingEdit> edits)
    {
        var byKey = edits.ToDictionary(edit => edit.Key, StringComparer.Ordinal);
        foreach (var field in AccountFileSetting.Fields)
            if (byKey.TryGetValue(field.Key, out var edit)) yield return (field, edit);
    }

    internal bool MatchesSavedImport(Seq<Account> accounts, Settings settings)
    {
        var byId = accounts.ToDictionary(a => Json.Id(a.Id), StringComparer.Ordinal);
        if (AddedAccounts.Length != 0) return AddedAccounts.All(a => byId.ContainsKey(a.Id));
        var fields = KnownSettings(Settings).ToArray();
        return Accounts.Length + Settings.Length > 0 &&
            Accounts.All(edit => byId.TryGetValue(edit.Id, out var account) && edit.Apply(account) == account) &&
            fields.Length == Settings.Length && fields.All(pair => pair.Field.Get(settings) == pair.Edit.New);
    }

    /// <summary>Something of the import is still here to take back.</summary>
    internal bool IsLeft(Seq<Account> accounts, Settings settings) =>
        accounts.Any(account => AddedAccounts.Any(added => added.SameLogin(account)) ||
            Accounts.FirstOrDefault(edit => edit.Id == Json.Id(account.Id)) is { } edit && edit.Undo(account) != account) ||
        KnownSettings(Settings).Any(pair => pair.Field.Get(settings) == pair.Edit.New);

    internal byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, Format);

    internal static AccountImportBackup Read(byte[] bytes)
    {
        var backup = JsonSerializer.Deserialize<AccountImportBackup>(bytes, Format);
        if (backup is not { Version: 1, AddedAccounts: not null, Accounts: not null, Settings: not null } ||
            backup.AddedAccounts.Any(a => a is null || !Guid.TryParse(a.Id, out _) || a.Kind is null || Providers.Parse(a.Provider) is null) ||
            backup.Accounts.Any(a => a is null || !Guid.TryParse(a.Id, out _) ||
                a.Name is { } name && (name.Old is null || name.New is null)) ||
            backup.Settings.Any(s => s is null || s.Key is null || s.New is null) ||
            backup.Settings.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count() != backup.Settings.Length)
            throw new AccountFileException(AccountFileError.Backup);
        foreach (var (field, edit) in KnownSettings(backup.Settings))
            if (!field.Allows(edit.New) || field.Type == AccountFileSetting.Kind.Integer &&
                !int.TryParse(edit.Old, System.Globalization.CultureInfo.InvariantCulture, out _))
                throw new AccountFileException(AccountFileError.Backup);
        return backup;
    }
}

public sealed partial class AppStore
{
    private bool accountImportInProgress;
    private TaskCompletionSource? accountImportWrite;

    private bool hasImportBackup;
    /// <summary>null: it can't be read. It is offered then, and the undo says what is wrong with it.</summary>
    private AccountImportBackup? importBackup;
    public bool CanUndoAccountImport => hasImportBackup && importBackup?.IsLeft(Accounts, Settings) != false;

    public Task<AccountFile.Exported> ExportAccountList()
    {
        var accounts = Accounts;
        var settings = Settings;
        return Task.Run(() => AccountFile.Export(accounts, settings, home.UserHome));
    }

    public async Task<AccountImportPlan> PlanAccountImport(AccountFile file, bool takeSettings = false)
    {
        var folders = await Task.Run(() => AccountFile.InspectFolders(file.Accounts.Select(a => a.Folder).OfType<string>(), home.UserHome));
        return new(file, Accounts, Settings, home.UserHome, folders.Facts, takeSettings, folders.Spellings);
    }

    public Task<AccountImportResult> ApplyAccountImport(AccountImportPlan plan) => ApplyAccountImport(plan, null, checkUsage: true);

    internal async Task<AccountImportResult> ApplyAccountImport(AccountImportPlan plan, Func<Guid>? makeId, bool checkUsage)
    {
        CheckAccountImport();
        if (!Accounts.Equals(plan.OriginalAccounts) || !SameSettings(Settings, plan.OriginalSettings) ||
            !string.Equals(home.UserHome, plan.Home, StringComparison.Ordinal))
            throw new AccountFileException(AccountFileError.Stale);
        accountImportInProgress = true;
        try
        {
            if (!plan.HasChanges)
            {
                await Task.Run(() => CheckFolders(plan));
                if (!Accounts.Equals(plan.OriginalAccounts) || !SameSettings(Settings, plan.OriginalSettings))
                    throw new AccountFileException(AccountFileError.Stale);
                return new([], [], [], CanUndoAccountImport);
            }

            var (list, next, added) = plan.Materialize(makeId);
            byte[] backup;
            try { backup = plan.Backup(added).Encode(); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                throw new AccountFileException(AccountFileError.Backup);
            }
            var commit = await CommitAccountImport(list, next, backup, () => CheckFolders(plan));
            added = added.Where(a => commit.Accounts.Any(saved => saved.Id == a.Id)).ToSeq();
            if (!checkUsage)
            {
                if (commit.RestartPolling) StartPolling(refreshImmediately: false);
                return new(added.Select(a => a.Name).ToSeq(), [], [], CanUndoAccountImport);
            }
            var geminiStarted = clock.GetTimestamp();
            await RefreshAfterAccountImport(commit.RestartPolling);
            var gemini = added.FirstOrDefault(a => a.Provider == Provider.Gemini);
            var uncheckedGemini = gemini is not null && !await WaitForImportedGemini(gemini, geminiStarted) ? gemini : null;
            var signedOut = added.Where(a => a.Id != uncheckedGemini?.Id && Accounts.Any(current => current.Id == a.Id) &&
                States.GetValueOrDefault(a.Id) switch
                {
                    AccountState.NotLoggedIn or AccountState.NeedsSignIn or AccountState.NeedsReauth => true,
                    null or AccountState.Idle => a.Kind is AccountKind.Remote,
                    _ => false,
                }).ToArray();
            var notes = signedOut.Select(SignInNote);
            if (uncheckedGemini is not null) notes = notes.Append($"“{uncheckedGemini.Name}” was not checked.");
            return new(added.Select(a => a.Name).ToSeq(), signedOut.Select(a => a.Name).ToSeq(), notes.ToSeq(), CanUndoAccountImport);
        }
        finally { accountImportInProgress = false; }
    }

    public async Task<AccountImportUndoResult> UndoAccountImport()
    {
        CheckAccountImport();
        if (!CanUndoAccountImport) throw new AccountFileException(AccountFileError.NoUndo);
        accountImportInProgress = true;
        try
        {
            AccountImportBackup backup;
            try { backup = await files.LoadOnWorker(files.ReadAccountImport); }
            catch (AccountFileException error) when (error.Error == AccountFileError.NoUndo)
            {
                hasImportBackup = false;
                NotifyChanged();
                throw;
            }
            CheckAccountImportCanWrite();
            var reserved = await credentials.ReserveUnsignedForAccountUndo(Accounts
                .Where(a => backup.AddedAccounts.Any(entry => entry.SameLogin(a))).Select(a => a.Id).ToArray());
            IReadOnlySet<Guid> removed = new HashSet<Guid>();
            AccountImportUndoResult result;
            bool restartPolling;
            try
            {
                CheckAccountImportCanWrite();
                var before = Accounts;
                var settingsBefore = Settings;
                (result, var list, var next, var removedIds) = ReverseAccountImport(backup, reserved, before, settingsBefore);
                var (saved, restart) = await CommitAccountImport(list, next, backup: null);
                restartPolling = restart;
                removed = removedIds.Where(id => !saved.Any(a => a.Id == id)).ToHashSet();
                if (removed.Count != removedIds.Count)
                {
                    var stillHere = saved.ToDictionary(a => a.Id);
                    var reviewed = before.Select(a => removedIds.Contains(a.Id) && stillHere.TryGetValue(a.Id, out var current) ? current : a);
                    (result, _, _, _) = ReverseAccountImport(backup, removed, reviewed.ToSeq(), settingsBefore);
                }
            }
            finally { credentials.FinishAccountUndo(reserved, removed); }
            await RefreshAfterAccountImport(restartPolling);
            return result;
        }
        finally { accountImportInProgress = false; }
    }

    private (AccountImportUndoResult Result, Seq<Account> List, Settings Next, IReadOnlySet<Guid> Removed)
        ReverseAccountImport(AccountImportBackup backup, IReadOnlySet<Guid> unsigned, Seq<Account> accounts, Settings settings)
    {
        var list = new List<Account>();
        var removed = new List<string>();
        var kept = new List<string>();
        var notes = new List<string>();
        var removedIds = new HashSet<Guid>();
        foreach (var account in accounts)
        {
            var id = Json.Id(account.Id);
            var nextAccount = account;
            if (backup.AddedAccounts.FirstOrDefault(a => a.Id == id) is { } added)
            {
                if (added.SameLogin(account) && unsigned.Contains(account.Id))
                {
                    removed.Add(account.Name);
                    removedIds.Add(account.Id);
                    notes.Add($"Removed “{account.Name}” from the list.");
                    continue;
                }
                kept.Add(account.Name);
                notes.Add($"Kept “{account.Name}”. Its sign-in changed, exists, or couldn't be checked.");
            }

            if (backup.Accounts.FirstOrDefault(a => a.Id == id) is { } edit)
            {
                nextAccount = edit.Undo(account);
                if (nextAccount != account) notes.Add($"Restored imported settings for “{account.Name}”.");
            }
            list.Add(nextAccount);
        }

        var next = settings;
        foreach (var (field, edit) in AccountImportBackup.KnownSettings(backup.Settings))
        {
            if (field.Get(next) != edit.New) continue;
            next = field.Set(next, edit.Old);
            if (field.Group != "thresholds") notes.Add($"Restored {edit.Label(field).ToLowerInvariant()}.");
        }
        if (next.Thresholds.Warning >= next.Thresholds.Critical)
        {
            next = next with { Thresholds = settings.Thresholds };
            notes.Add("Kept the alert thresholds so the warning stays below critical.");
        }
        else if (next.Thresholds != settings.Thresholds) notes.Add("Restored alert thresholds.");
        return (new(removed.ToSeq(), kept.ToSeq(), notes.ToSeq()), list.ToSeq(), next, removedIds);
    }

    private void CheckAccountImport()
    {
        if (accountImportInProgress) throw new AccountFileException(AccountFileError.Busy);
        CheckAccountImportCanWrite();
    }

    private void CheckAccountImportCanWrite()
    {
        if (!Loaded || stopping) throw new AccountFileException(AccountFileError.Save);
    }

    private static void CheckFolders(AccountImportPlan plan)
    {
        var (facts, spellings) = AccountFile.InspectFolders(plan.FolderFacts.Keys, plan.Home);
        if (!SameFolders(facts, plan.FolderFacts) || !SameFolders(spellings, plan.FolderSpellings))
            throw new AccountFileException(AccountFileError.Stale);
    }

    private static bool SameFolders<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var value) &&
            EqualityComparer<T>.Default.Equals(pair.Value, value));

    private static bool SameSettings(Settings a, Settings b) =>
        a with { AlertStyles = b.AlertStyles } == b && a.AlertStyles.Count == b.AlertStyles.Count &&
        a.AlertStyles.All(pair => b.AlertStyles.GetValueOrDefault(pair.Key) == pair.Value);

    private async Task<(Seq<Account> Accounts, bool RestartPolling)> CommitAccountImport(Seq<Account> list, Settings next, byte[]? backup, Action? validate = null)
    {
        var before = Accounts;
        var settingsBefore = Settings;
        var snapshot = Preferences(list, next);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool saveMerged = false;
        // A save queued by a sign-in or setting during disk I/O must take its snapshot after publication.
        accountImportWrite = completed;
        try
        {
            await files.Enqueue(() =>
            {
                byte[] bytes;
                try { bytes = StateFile.Encode(snapshot); }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
                {
                    throw new AccountFileException(AccountFileError.Save);
                }
                validate?.Invoke();
                files.WriteAccountImport(bytes, backup);
            });
            unsaved = false;
            var live = Accounts;
            var liveSettings = Settings;
            var merged = live.Equals(before) ? list : MergeImportedAccounts(before, list, live);
            var mergedSettings = liveSettings == settingsBefore ? next : MergeImportedSettings(settingsBefore, next, liveSettings);
            ReplaceAccounts(merged, []);
            bool restartPolling = Settings.PollSeconds != mergedSettings.PollSeconds && pollTimer is not null;
            if (restartPolling) StopPolling();
            SetSettings(mergedSettings, restartPolling: false);
            (hasImportBackup, importBackup) = (backup is not null, backup is null ? null : AccountImportBackup.Read(backup));
            NotifyChanged();
            saveMerged = !merged.Equals(list) || !SameSettings(next, mergedSettings);
            await BestEffort(SaveCommandState());
            return (merged, restartPolling);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AccountFileException(AccountFileError.Save);
        }
        finally
        {
            accountImportWrite = null;
            if (saveMerged) _ = BestEffort(TrackAccountSave(Save()));
            completed.SetResult();
        }
    }

    private static Seq<Account> MergeImportedAccounts(Seq<Account> before, Seq<Account> imported, Seq<Account> live)
    {
        var old = before.ToDictionary(a => a.Id);
        var next = imported.ToDictionary(a => a.Id);
        var merged = new List<Account>();
        foreach (var account in live)
        {
            if (!old.TryGetValue(account.Id, out var previous))
            {
                merged.Add(account);
                continue;
            }
            if (!next.TryGetValue(account.Id, out var changed))
            {
                // An undo may remove only the same kind of account without its own sign-in.
                if (!SameSignIn(previous, account)) merged.Add(account);
                continue;
            }
            merged.Add(account with
            {
                Name = account.Name == previous.Name ? changed.Name : account.Name,
                Placement = account.Placement == previous.Placement ? changed.Placement : account.Placement,
                DesktopAlerts = account.DesktopAlerts == previous.DesktopAlerts ? changed.DesktopAlerts : account.DesktopAlerts,
            });
        }
        foreach (var addition in imported.Where(a => !old.ContainsKey(a.Id)))
        {
            bool duplicate = addition.Provider == Provider.Gemini ? merged.Any(a => a.Provider == Provider.Gemini) :
                addition.LocalPath is { } folder ? merged.Any(a => a.Provider == addition.Provider &&
                    a.LocalPath is { } other && Paths.Same(folder, other)) :
                OwnLoginMatch(merged, addition);
            if (!duplicate) merged.Add(addition);
        }
        return merged.ToSeq();
    }

    private static bool OwnLoginMatch(List<Account> accounts, Account addition)
    {
        var name = AccountFile.AsciiFold(addition.Name);
        var matches = accounts.Where(a => AccountFile.AsciiFold(a.Name) == name).Take(2).ToArray();
        return matches is [{ Kind: AccountKind.Remote } match] && match.Provider == addition.Provider;
    }

    private static Settings MergeImportedSettings(Settings before, Settings imported, Settings live)
    {
        var merged = live;
        foreach (var field in AccountFileSetting.Fields)
        {
            var original = field.Get(before);
            var value = field.Get(imported);
            if (original != value && field.Get(live) == original) merged = field.Set(merged, value);
        }
        return merged.Thresholds.Warning < merged.Thresholds.Critical ? merged : merged with { Thresholds = live.Thresholds };
    }

    private async Task RefreshAfterAccountImport(bool restartPolling)
    {
        try
        {
            await Refresh(force: true);
            if (refreshTask is { IsCompleted: false } active) await active;
        }
        finally
        {
            if (restartPolling) StartPolling(refreshImmediately: false);
        }
    }

    private async Task<bool> WaitForImportedGemini(Account account, long started)
    {
        while (!stopping && Accounts.Any(a => a.Id == account.Id))
        {
            if (States.GetValueOrDefault(account.Id) is not (null or AccountState.Idle)) return true;
            var remaining = TimeSpan.FromSeconds(20) - clock.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) return false;
            // An older check may be for an account removed while it was running.
            if (!geminiPolling) geminiTask = PollGemini(account.Id, Version(account.Id), lifetime.Token);
            try { await geminiTask!.WaitAsync(remaining, clock, lifetime.Token); }
            catch (TimeoutException) { return false; }
            catch (OperationCanceledException) when (stopping) { return true; }
        }
        return true;
    }

    private static string SignInNote(Account account) => $"“{account.Name}” needs a sign-in." + ((account.Provider, account.Kind) switch
    {
        (Provider.Claude, AccountKind.Remote) => " Choose Sign In Again…",
        (Provider.Claude, _) => " Sign in to Claude Code in its profile.",
        (Provider.Codex, _) => " Run codex login in its profile.",
        (Provider.Gemini, _) => " Run agy login.",
        _ => "",
    });
}
