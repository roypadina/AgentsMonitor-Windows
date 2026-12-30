using System.Text.Json.Nodes;

namespace AgentsMonitor.Tests.Vectors;

public sealed class CommandVectorTests
{
    [Fact]
    public void CommandsMatchMac()
    {
        VectorFile.Run("commands", test =>
        {
            var args = test.In["args"]!.AsArray().Select(word => word!.GetValue<string>()).ToArray();
            string home = FixturePath(test.S("home"));
            var call = new CommandCall(args, Json.Str(test.In, "input"), FixturePath(test.S("folder")));
            var id = Json.Id(test.In["generatedIds"]![0])!.Value;
            var state = test.In["state"] is JsonObject document ? new CommandState((JsonObject)document.DeepClone()) : null;
            var history = test.In["history"]!.AsArray().Select(UsageSample.Read).OfType<UsageSample>().ToArray();
            var host = state is not null && test.B("running") ? new Fixture(state, home, test.Now, test.In) : null;
            var answer = new CommandEngine(makeId: () => id).Run(call, state, history, test.Now, home, host).GetAwaiter().GetResult();
            var actualState = (host?.State() ?? state)?.Document;
            // Compare the snapshot's exact canonical bytes as well as stdout, stderr and exit.
            var expectedState = test.Out["stateAfter"];
            Assert.Equal(CommandValue.Write(expectedState), CommandValue.Write(actualState));
            return new JsonObject
            {
                ["out"] = answer.Out, ["err"] = answer.Err, ["exit"] = answer.Exit,
                ["stateAfter"] = actualState?.DeepClone()
            };
        });
    }

    // Fixture input | Windows | Reason
    // /fixture/... and /outside/... | X:\fixture\... and X:\outside\... | Fully qualified paths need a drive. Answers and state stay identical.
    private static string FixturePath(string path) => OperatingSystem.IsWindows() ? @"X:" + path.Replace('/', '\\') : path;

    private sealed class Fixture(CommandState current, string home, DateTimeOffset now, JsonNode input) : ICommandHost
    {
        private CommandState state = current.Clone();
        public CommandState State() => state.Clone();

        public Task<bool> Commit(CommandState before, CommandState after, IReadOnlyDictionary<Guid, string> additions)
        {
            if (Json.Bool(input, "failSwitch") == true) throw new InvalidOperationException();
            state = after.Clone();
            return Task.FromResult(true);
        }

        public Task Refresh(bool start = true)
        {
            if (start) state.Document["lastAt"] = Json.Epoch(now);
            return Task.CompletedTask;
        }

        public Task<Account?> ReadFolder(string path, Provider provider)
        {
            if (Json.Bool(input, "changeWhileReadingFolder") == true) state.Settings["alerts.enabled"] = false;
            var account = Account.Read(input["folderAccount"]);
            return Task.FromResult(account?.LocalPath is { } local ? account with { Kind = new AccountKind.Local(FixturePath(local)) } : account);
        }

        public Task<bool?> OwnLoginKept(Guid id) => Task.FromResult(Json.Bool(input, "ownLoginKept"));

        public Task<AccountImportPlan> PlanImport(AccountFile file, bool takeSettings) => Task.FromResult(new AccountImportPlan(
            file, RealAccounts(), RealSettings(), home, Missing(file.Accounts.Select(a => a.Folder).OfType<string>()), takeSettings));

        public Task ApplyImport(AccountImportPlan plan, Func<Guid> makeId)
        {
            var staged = plan.Materialize(makeId);
            var rows = new JsonArray();
            foreach (var account in staged.Accounts)
            {
                var existing = state.Profiles.FirstOrDefault(profile => CommandState.Id(profile) == Json.Id(account.Id));
                var row = existing is null ? CommandState.Profile(account, home) : (JsonObject)existing.DeepClone();
                row["name"] = account.Name;
                row["placement"] = account.Placement.Stored();
                row["desktopAlerts"] = account.DesktopAlerts;
                rows.Add(row);
            }
            state.Document["accounts"] = rows;
            foreach (var entry in CommandSettings.Entries)
                if (entry.Read is { } read && !JsonNode.DeepEquals(read(staged.Settings), read(plan.OriginalSettings)))
                    state.Settings[entry.Key] = read(staged.Settings);
            return Task.CompletedTask;
        }

        public Task<string> Export()
        {
            var accounts = RealAccounts();
            var folders = accounts.Where(a => a.LocalPath is not null)
                .Select(a => AccountFile.PortableFolder(a.LocalPath!, a.Provider, home)).OfType<string>();
            return Task.FromResult(AccountFile.Export(accounts, RealSettings(), home, Missing(folders)).Text);
        }

        private static Dictionary<string, AccountFile.FolderFact> Missing(IEnumerable<string> folders) =>
            folders.Distinct(StringComparer.Ordinal).ToDictionary(folder => folder, _ => AccountFile.FolderFact.Missing, StringComparer.Ordinal);

        private Settings RealSettings()
        {
            var result = new Settings { CommandsMayChangeProtected = Json.Bool(state.Settings, "commands.allowProtected") == true };
            foreach (var entry in CommandSettings.Entries)
                if (entry.Write is { } write && state.Settings[entry.Key] is { } held) result = write(result, held);
            return result;
        }

        private Seq<Account> RealAccounts() => state.Profiles.Select(profile => new Account
        {
            Id = Json.Id(profile["id"])!.Value, Name = Json.Str(profile, "name")!,
            Provider = Providers.Parse(Json.Str(profile, "provider"))!.Value,
            Kind = Json.Str(profile, "folder") is { } folder ? new AccountKind.Local(folder.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(home, folder[2..]) : FixturePath("/outside/profile")) : new AccountKind.Remote(),
            Placement = Placements.Parse(Json.Str(profile, "placement"))!.Value,
            DesktopAlerts = Json.Bool(profile, "desktopAlerts") == true, NtfyEnabled = Json.Bool(profile, "ntfyAlerts") == true
        }).ToSeq();
    }
}
