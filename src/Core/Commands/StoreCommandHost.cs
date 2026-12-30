using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;

namespace AgentsMonitor;

public sealed partial class AppStore
{
    /// <summary>Bind the command engine and snapshot to this store. Call on the store's synchronization context.</summary>
    public StoreCommandHost Commands(string version, ClaudeProfiles? profiles = null,
        Func<string, bool?>? readSwitch = null, Action<string, bool>? writeSwitch = null) =>
        new(this, version, profiles, readSwitch, writeSwitch);

    public sealed class StoreCommandHost
    {
        private readonly AppStore store;
        private readonly CommandEngine engine;
        private readonly Host host;

        internal StoreCommandHost(AppStore store, string version, ClaudeProfiles? profiles,
            Func<string, bool?>? readSwitch, Action<string, bool>? writeSwitch)
        {
            this.store = store;
            engine = new(version, time: store.clock);
            host = new(store, version, profiles, readSwitch, writeSwitch);
        }

        public byte[] Snapshot() => host.State().Encode();

        public async Task<CommandAnswer> Run(CommandCall call)
        {
            var now = store.clock.GetUtcNow();
            var history = await CommandEngine.Samples(call, store.usageHistory.FilePath, now, default);
            return await engine.Run(call, null, history, now, store.home.UserHome, host);
        }
    }

    private sealed class Host(AppStore store, string version, ClaudeProfiles? profiles,
        Func<string, bool?>? readSwitch, Action<string, bool>? writeSwitch) : ICommandHost
    {
        private AppHome Home => store.home;

        public CommandState State()
        {
            var now = store.clock.GetUtcNow();
            var state = AgentsMonitor.CommandState.Create(version, now);
            var router = store.OpenRouterState.Numbers;
            var secrets = new[] { store.Settings.NtfyDefaultTopic, store.Settings.OpenRouter.NtfyTopicOverride }
                .Concat(store.Accounts.Select(a => a.NtfyTopicOverride)).Concat(store.OpenRouterKeys.Select(key => key.LastLabel))
                .Concat(router?.Keys.Select(key => key.Label) ?? []).Concat(store.LastAnthropicSnapshot?.Keys.Select(key => key.Hint) ?? [])
                .OfType<string>().Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(value => value.Length).ToArray();
            var folders = store.Accounts.Select(account => account.LocalPath).OfType<string>().Where(path => path.Length > 0)
                .Distinct(StringComparer.Ordinal).OrderByDescending(path => path.Length).ToArray();
            string? Scrub(string? value)
            {
                if (value is null) return null;
                foreach (var secret in secrets) value = value.Replace(secret, "(hidden)", StringComparison.Ordinal);
                foreach (var folder in folders)
                    value = value.Replace(folder, AgentsMonitor.CommandState.DisplayPath(folder, Home.UserHome)!, CommandPlace.Comparison);
                return Outside(value);
            }

            if (store.LastRefresh is { } last) state.Document["lastAt"] = Json.Epoch(last);
            state.Document["refreshing"] = store.IsRefreshing || store.geminiPolling;
            if (!Home.MadeUp) state.Document["settingsPath"] = AgentsMonitor.CommandState.DisplayPath(Home.File("state.json"), Home.UserHome);
            foreach (var entry in CommandSettings.Entries)
            {
                if (entry.Read is { } read) state.Settings[entry.Key] = read(store.Settings);
                else if (entry.Switch && readSwitch?.Invoke(entry.Key) is { } enabled)
                    state.Settings[entry.Key] = enabled;
            }
            state.Settings["keys.anthropicPeriod"] = Names.Of(store.AnthropicPeriod);
            state.Settings["alerts.ntfyToken"] = Secret(Presence(Ntfy.SecretName(Ntfy.Secret.Token)));
            state.Settings["alerts.ntfyFallback"] = Secret(Presence(Ntfy.SecretName(Ntfy.Secret.FallbackUrl)));
            state.Settings["keys.anthropicConnected"] = Secret(Presence(AgentsMonitor.AnthropicSpend.AdminSecret));
            state.Settings["keys.openRouterConnected"] = Secret(store.OpenRouterConfigured);
            state.Document["managementKeySet"] = store.Settings.OpenRouter.ManagementKeyConfigured;
            foreach (var account in store.Accounts.Where(a => a.Provider != Provider.OpenRouter))
            {
                var row = AgentsMonitor.CommandState.Profile(account, Home.UserHome, store.AccountEmails.GetValueOrDefault(account.Id));
                var status = store.States.GetValueOrDefault(account.Id);
                string? error = status switch { AccountState.Stale stale => stale.Error, AccountState.Failed failed => failed.Message, _ => null };
                row["state"] = status switch
                {
                    AccountState.Ok => "ok", AccountState.Stale => "stale", AccountState.NotLoggedIn => "signed-out",
                    AccountState.Denied => "refused", AccountState.NeedsSignIn or AccountState.NeedsReauth => "needs-sign-in",
                    AccountState.RateLimited => "paused", AccountState.Failed => "failed", _ => "waiting"
                };
                var retry = status is AccountState.RateLimited limited ? limited.Until : (DateTimeOffset?)null;
                if (store.rateLimitedUntil.TryGetValue(account.Id, out var until))
                {
                    if (until > now && until - now <= BackoffLadder.Longest)
                    {
                        row["state"] = "paused";
                        retry = until;
                    }
                    if (Json.Str(row, "state") is "paused" or "stale") error = null;
                }
                if (retry is { } at) row["retryAt"] = Json.Epoch(at);
                AgentsMonitor.CommandState.Optional(row, "error", Scrub(error));
                if ((status?.Numbers ?? store.lastSnapshot.GetValueOrDefault(account.Id)) is { } snapshot)
                    row["numbers"] = Numbers(snapshot, Scrub);
                state.Accounts.Add(row);
            }

            var sources = store.SpendSources;
            state.Document["sources"] = Obj(("openRouter", Source(sources.OpenRouter)), ("anthropic", Source(sources.Anthropic)));
            if (router?.Balance?.Usd is { } balance && double.IsFinite(balance)) state.Document["balance"] = balance;
            string? routerError = Scrub(store.OpenRouterState switch
            {
                OpenRouterState.Stale stale => stale.Error, OpenRouterState.Failed failed => failed.Message, _ => router?.ManagementError
            });
            var lines = store.KeyLines.ToLookup(line => line.Ref);
            var reported = (router?.Keys ?? []).ToLookup(key => key.Id, StringComparer.Ordinal);
            foreach (var config in store.OpenRouterKeys.Where(key => CommandKeyId(key.Id)))
            {
                var reference = new KeyRef(KeyProvider.OpenRouter, config.Id);
                var remote = reported[config.Id].FirstOrDefault();
                state.Keys.Add(KeyRow(reference, config.Nickname, config.Placement, config.Counted, lines[reference].FirstOrDefault(),
                    Scrub(remote?.Name ?? config.LastName), Scrub(remote?.Error) ?? routerError));
            }
            var anthropicError = store.AnthropicSpend is AnthropicSpendState.Failed failedSpend ? Scrub(failedSpend.Message) : null;
            foreach (var line in store.KeyLines.Where(line => line.Ref.Provider == KeyProvider.Anthropic && CommandKeyId(line.Ref.Id)))
                state.Keys.Add(KeyRow(line.Ref, null, line.Placement, line.Counted, line, Scrub(line.Name), anthropicError));
            state.Document["totals"] = Arr(store.SpendGroups, group => group.Write());
            state.Document["rules"] = Arr(store.SpendRules, rule => rule.Write());
            return state;
        }

        private bool? Presence(string name)
        {
            if (Home.MadeUp) return false;
            try { return store.secrets.Exists(name); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CredentialException) { return null; }
        }

        private static bool CommandKeyId(string id) => id.All(c => c is >= '\x21' and <= '\x7e');

        private static JsonObject KeyRow(KeyRef reference, string? name, Placement placement, bool counted, KeyLine? line,
            string? outsideName, string? error)
        {
            var row = Obj(("ref", reference.ToString()), ("placement", placement.Stored()), ("counted", counted), ("stale", line?.Stale ?? false));
            AgentsMonitor.CommandState.Optional(row, "name", name is null ? null : Clean(name));
            AgentsMonitor.CommandState.Optional(row, "outsideName", outsideName);
            AgentsMonitor.CommandState.Optional(row, "error", error);
            foreach (var (key, value) in new[] { ("today", line?.Today), ("week", line?.Week), ("month", line?.Month) })
                if (value is { } amount && double.IsFinite(amount)) row[key] = amount;
            return row;
        }

        private static string Source(ProviderData source) => source switch
        {
            ProviderData.Ok => "ok", ProviderData.OkStale => "stale", ProviderData.NotLoaded => "waiting", _ => "off"
        };

        private static JsonObject Numbers(UsageSnapshot snapshot, Func<string?, string?> scrub)
        {
            var row = Obj(("at", Json.Epoch(snapshot.FetchedAt)), ("limits", Arr(snapshot.Limits, limit => AgentsMonitor.CommandState.Limit(limit, scrub))),
                ("limitResets", Arr(snapshot.Resets, reset =>
                {
                    var result = Obj(("left", reset.Left), ("usableNow", reset.UsableNow));
                    if (reset.ExpiresAt is { } expiresAt) result["expiresAt"] = Json.Epoch(expiresAt);
                    return result;
                })), ("workspaceBlocked", snapshot.WorkspaceBlocked || snapshot.Limits.Any(limit => limit.Kind == "workspace_limit" && limit.Percent >= 100)),
                ("notes", Arr(snapshot.Notes.Select(scrub).OfType<string>(), note => note)));
            AgentsMonitor.CommandState.Optional(row, "plan", scrub(snapshot.Plan));
            if (snapshot.Spend is { } spend)
            {
                double scale = Math.Pow(10, Math.Clamp(spend.Exponent, 0, 12));
                var extra = Obj(("on", spend.Enabled), ("used", spend.UsedMinor / scale), ("percent", spend.Percent),
                    ("outOfCredits", spend.DisabledReason == "out_of_credits"));
                if (spend.LimitMinor is { } limit) extra["limit"] = limit / scale;
                if (spend.Currency.Length == 3 && spend.Currency.All(c => c is >= 'A' and <= 'Z')) extra["currency"] = spend.Currency;
                row["extraUsage"] = extra;
            }
            return row;
        }

        public IReadOnlyList<UsageSample> RecentSamples() => store.History.Values.SelectMany(samples => samples).ToArray();

        public async Task Refresh(bool start = true)
        {
            if (store.refreshTask is { IsCompleted: false } active) await active;
            else if (start) await store.Refresh();
            if (store.geminiTask is { } gemini) await gemini;
        }

        public async Task<Account?> ReadFolder(string path, Provider provider)
        {
            if (profiles is null || Paths.InWsl(path) || Home.MadeUp && !CommandPlace.Under(path, Home.UserHome)) return null;
            string? ResolveFolder(string folder)
            {
                string full = CommandPlace.Resolve(folder);
                return Paths.InWsl(full) || Home.MadeUp && !CommandPlace.Under(full, Home.UserHome) ? null : full;
            }

            var paths = store.Accounts.Where(a => a.Provider == provider).Select(a => a.LocalPath).OfType<string>().ToArray();
            return await Task.Run(async () =>
            {
                try
                {
                    string? full = ResolveFolder(path);
                    if (full is null || !Directory.Exists(full)) return null;
                    if (paths.Any(old => string.Equals(ResolveFolder(old), full, CommandPlace.Comparison)))
                        throw CommandFailure.Invalid("This profile is already monitored.");
                    bool claude = provider == Provider.Claude;
                    bool defaultClaude = string.Equals(full, Path.Combine(Home.UserHome, ".claude"), CommandPlace.Comparison);
                    if (!ClaudeProfiles.SafeAccountFilePaths(full, Home.UserHome, claude, claude && defaultClaude, true)) return null;
                    if (!claude) return await profiles.CodexAccount(full);
                    if (await profiles.Login(full, true, default) is not { Fault: null, Token.Length: > 0 }) return null;
                    var email = await profiles.Email(full, look: true);
                    return new Account { Name = email ?? Path.GetFileName(full), Kind = new AccountKind.Local(full), LoginEmail = email };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CredentialException) { return null; }
            });
        }

        public async Task<bool?> OwnLoginKept(Guid id)
        {
            if (store.credentials is CredentialStore credentials)
            {
                var reserved = await credentials.ReserveUnsignedForAccountUndo([id]);
                credentials.FinishAccountUndo(reserved, new HashSet<Guid>());
                return !reserved.Contains(id);
            }
            return await Task.Run(() => store.secrets.Exists(CredentialStore.SecretName(id)));
        }

        public Task<AccountImportPlan> PlanImport(AccountFile file, bool takeSettings) => store.PlanAccountImport(file, takeSettings);
        public Task ApplyImport(AccountImportPlan plan, Func<Guid> makeId) => store.ApplyAccountImport(plan, makeId, checkUsage: false);
        public async Task<string> Export() => (await store.ExportAccountList()).Text;

        public async Task<bool> Commit(CommandState before, CommandState after, IReadOnlyDictionary<Guid, string> additions)
        {
            var remaining = after.Profiles.Select(a => Json.Id(a["id"])!.Value).ToHashSet();
            var removed = before.Profiles.Select(a => Json.Id(a["id"])!.Value).Where(id => !remaining.Contains(id)).ToHashSet();
            var credentials = store.credentials as CredentialStore;
            IReadOnlySet<Guid> reserved = credentials is not null && removed.Count > 0
                ? await credentials.ReserveUnsignedForAccountUndo(removed) : new HashSet<Guid>();
            bool applied = false;
            try
            {
                if (credentials is not null && !reserved.SetEquals(removed))
                    throw CommandFailure.Invalid("Remove it in the app.");
                store.CheckAccountImport();
                if (!before.Matches(State())) throw CommandFailure.Changed();
                var written = Apply(before, after, additions);
                applied = true;
                try { await written; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    store.OnFault?.Invoke(ex);
                    return false;  // Save marked the preferences unsaved, for the next poll or quit.
                }
                return true;
            }
            finally { credentials?.FinishAccountUndo(reserved, applied ? removed : new HashSet<Guid>()); }
        }

        private Task Apply(CommandState before, CommandState after, IReadOnlyDictionary<Guid, string> additions)
        {
            var settings = store.Settings;
            var period = store.AnthropicPeriod;
            var switches = new List<(string Key, bool On)>();
            foreach (var entry in CommandSettings.Entries)
            {
                if (!after.Settings.TryGetPropertyValue(entry.Key, out var value) || JsonNode.DeepEquals(before.Settings[entry.Key], value)) continue;
                if (entry.Switch && StoredJson.Boolean(value) is { } on) switches.Add((entry.Key, on));
                else if (entry.Key == "keys.anthropicPeriod") period = Names.Parse<AnthropicPeriod>(Text(value))!.Value;
                else if (entry.Write is { } write) settings = write(settings, value);
            }
            var originals = store.Accounts.ToDictionary(account => account.Id);
            var originalProfiles = before.Profiles.ToDictionary(profile => Json.Id(profile["id"])!.Value);
            var accounts = after.Profiles.Select(row =>
            {
                var id = Json.Id(row["id"])!.Value;
                var name = Json.Str(row, "name")!;
                if (originals.TryGetValue(id, out var original) && originalProfiles.TryGetValue(id, out var profile))
                    return original with
                    {
                        Name = name == Json.Str(profile, "name") ? original.Name : name,
                        Placement = Placements.Parse(Json.Str(row, "placement"))!.Value,
                        DesktopAlerts = Json.Bool(row, "desktopAlerts") == true, NtfyEnabled = Json.Bool(row, "ntfyAlerts") == true
                    };
                if (!additions.TryGetValue(id, out var folder)) throw CommandFailure.Changed();
                return new Account { Id = id, Name = name, Kind = new AccountKind.Local(folder), Provider = Providers.Parse(Json.Str(row, "provider"))!.Value };
            }).ToList();
            foreach (var (account, index) in store.Accounts.Select((a, index) => (a, index)))
                if (!originalProfiles.ContainsKey(account.Id)) accounts.Insert(Math.Min(index, accounts.Count), account);

            var configs = store.OpenRouterKeys.ToDictionary(config => config.Id, StringComparer.Ordinal);
            var oldKeys = before.Keys.OfType<JsonObject>().ToDictionary(AgentsMonitor.CommandState.Ref, StringComparer.Ordinal);
            var routerKeys = new List<OpenRouterKeyConfig>();
            var shownKeys = new List<KeyRef>();
            var prefs = store.AnthropicKeyPrefs;
            foreach (var row in after.Keys.OfType<JsonObject>())
            {
                var reference = KeyRef.Parse(AgentsMonitor.CommandState.Ref(row))!.Value;
                var old = oldKeys[reference.ToString()];
                var placement = Placements.Parse(Json.Str(row, "placement"))!.Value;
                bool counted = Json.Bool(row, "counted") == true;
                if (placement != Placement.Hidden) shownKeys.Add(reference);
                if (reference.Provider == KeyProvider.OpenRouter)
                {
                    var config = configs[reference.Id];
                    var name = Json.Str(row, "name");
                    routerKeys.Add(config with
                    {
                        Nickname = name == Json.Str(old, "name") ? config.Nickname : name, Placement = placement, Counted = counted
                    });
                }
                else if (Json.Str(old, "placement") != placement.Stored() || Json.Bool(old, "counted") != counted)
                {
                    var pref = new KeyPrefs { Placement = placement, Counted = counted };
                    prefs = pref == new KeyPrefs() ? prefs.Remove(reference.Id) : prefs.SetItem(reference.Id, pref);
                }
            }
            foreach (var (config, index) in store.OpenRouterKeys.Select((key, index) => (key, index)))
                if (!CommandKeyId(config.Id)) routerKeys.Insert(Math.Min(index, routerKeys.Count), config);

            var groups = after.Totals.Select(SpendGroup.Read).OfType<SpendGroup>().ToSeq();
            var rules = after.Rules.Select(SpendRule.Read).OfType<SpendRule>().ToSeq();

            foreach (var (key, on) in switches)
            {
                if (writeSwitch is null) throw CommandFailure.Invalid("This app switch is unavailable.");
                writeSwitch(key, on);
            }
            bool reschedule = settings.PollSeconds != store.Settings.PollSeconds && store.pollTimer is not null;
            store.SetSettings(settings, restartPolling: false);
            store.AnthropicPeriod = period;
            store.ReplaceAccounts(accounts.ToSeq(), additions.Keys.ToArray());
            store.UpdateOpenRouterKeys(routerKeys.ToSeq());
            store.AnthropicKeyPrefs = prefs;
            store.EndNewKeyNotice(shownKeys);
            store.SpendGroups = groups;
            store.SpendRules = rules;
            store.NotifyChanged();
            // A later UI save must not replace the write that this command is waiting for.
            var written = store.Save(coalesce: false);
            if (reschedule) store.StartPolling(refreshImmediately: false);
            return written;
        }
    }
}
