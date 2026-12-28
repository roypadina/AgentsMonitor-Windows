namespace AgentsMonitor.App;

/// <summary>
/// What is behind the screens, made and joined once. Make it on the window's thread, and only after the lock of its data folder is held:
/// two copies would renew the same own login and lose it.
/// </summary>
internal sealed class Backend : IDisposable
{
    public AppHome Home { get; }
    public TimeProvider Clock { get; }
    public ISecretStore Secrets { get; }
    public AppStore Store { get; }
    public ClaudeProfiles Profiles { get; }
    public CredentialStore Credentials { get; }
    /// <summary>What the account sheets do to the list.</summary>
    public AccountChanges Changes { get; }
    public NtfySender Ntfy { get; }

    private readonly IQuestions questions;
    private readonly ClaudeSignIn signIn;
    private readonly UsageServices services;

    public Backend(AppHome home, Endpoints endpoints, ISecretStore secrets, IQuestions questions, TimeProvider clock, Log log)
    {
        (Home, Secrets, Clock, this.questions) = (home, secrets, clock, questions);
        var files = new LoginFiles(home, clock);
        Profiles = new(home, files, clock);
        Credentials = new(Profiles, secrets, endpoints, clock);
        signIn = new(home, files, new Platform.ProcessStarter(), clock, SignInPage.Opener);
        var cache = new FolderUsageCache(home, clock);
        services = new(home, endpoints, cache, clock);
        // The store calls these three on a worker, so waiting there holds nobody up.
        string? Email(string folder) => Profiles.Email(folder).GetAwaiter().GetResult();
        Store = new(home, services, Credentials, secrets, clock, () => Profiles.DiscoverAccounts().GetAwaiter().GetResult().ToSeq(), Email,
            folder => cache.Seed(folder, Email(folder)));
        Changes = new(home, files, Profiles, Credentials, Store, questions, (account, state) => Words.CompactNote(account, state)?.Text);
        Ntfy = new(secrets, clock, log: log.Say);
    }

    /// <summary>One per sheet, as on the Mac. It goes on when its sheet is closed.</summary>
    public SignInFlow NewSignInFlow()
    {
        var made = new SignInFlow(signIn, Credentials, Store, questions, () => !endingSignIns);
        made.Changed += () =>
        {
            if (made.Running) flows.Add(made);
            else flows.Remove(made);
        };
        return made;
    }

    private readonly HashSet<SignInFlow> flows = [];
    private bool endingSignIns;
    private Task? savingSignIns;

    public void EndSignIns()
    {
        if (endingSignIns) return;
        endingSignIns = true;
        Store.StopPolling();
        savingSignIns = Task.WhenAll(flows.ToArray().Select(flow => flow.Stop()));
    }

    /// <summary>What an update would interrupt now, for the user; null: nothing. A login being renewed or fetched exists only once.</summary>
    public string? BusyWith => flows.Any(flow => flow.Running) ? "a sign-in is running in your browser" : Credentials.Renewing ? "a login is being renewed" : null;

    /// <summary>Saves what is there and lets a renewal end. The app can go on afterwards.</summary>
    public async Task Settle(CancellationToken stop)
    {
        await Credentials.Finish(requireSaved: true).WaitAsync(stop);
        await Store.Save().WaitAsync(stop);
    }

    public Task SweepLeftovers() => Task.Run(() => signIn.SweepLeftovers());

    /// <summary>Ends polling and waits for what is on its way to the disk: files and alerts at most 3 s, a login being renewed as long as the server takes, at most a minute (cut short it could be lost).</summary>
    public async Task Stop()
    {
        EndSignIns();
        await Task.WhenAny(savingSignIns!, Task.Delay(TimeSpan.FromSeconds(3), Clock));
        var files = Store.Stop();
        await Task.WhenAny(Credentials.Finish(), Task.Delay(TimeSpan.FromSeconds(62)));
        await Task.WhenAny(Ntfy.Finish(), Task.Delay(TimeSpan.FromSeconds(3)));
        await files;
    }

    public void Dispose()
    {
        services.Dispose();
        Ntfy.Dispose();
    }
}
