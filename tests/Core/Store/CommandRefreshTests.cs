namespace AgentsMonitor.Tests;

public sealed partial class StoreSmokeTests
{
    [Fact]
    public Task APrePollEmailReadDoesNotBlockAnotherProfile() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var slow = new Account { Name = "Slow", Kind = new AccountKind.Local(Path.Combine(home.UserHome, "slow")) };
        var fast = new Account { Name = "Fast", Kind = new AccountKind.Local(Path.Combine(home.UserHome, "fast")) };
        var request = new Requests();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawFast = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new AppStore(home, request, request, new MemorySecrets(), new TestClock(Now), () => [slow, fast], folder =>
        {
            if (folder == slow.LocalPath)
            {
                sawSlow.SetResult();
                release.Task.GetAwaiter().GetResult();
                return "slow@example.invalid";
            }
            sawFast.SetResult();
            return "fast@example.invalid";
        });
        try
        {
            await store.Start();
            store.StopPolling();
            await sawSlow.Task.WaitAsync(TestTimeout);
            await sawFast.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(request.HasClaudeCall);
            release.TrySetResult();
            for (int i = 0; i < 2; i++) (await request.NextClaude()).Reply.SetResult(Snapshot(Now));
            await Until(() => !store.IsRefreshing);
            Assert.Equal("slow@example.invalid", store.AccountEmails[slow.Id]);
            Assert.Equal("fast@example.invalid", store.AccountEmails[fast.Id]);
        }
        finally
        {
            release.TrySetResult();
            await store.Stop();
        }
    });

    [Fact]
    public Task ForcedChecksSkipOnlyRecentlyReadOwnClaudeLogins() => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now);
        var request = new Requests();
        var own = Own();
        var local = new Account { Name = "Local", Kind = new AccountKind.Local(Path.Combine(home.UserHome, "local")) };
        var store = new AppStore(home, request, request, new MemorySecrets(), clock, () => [], _ => null) { Loaded = true };
        try
        {
            await store.SetAccounts([own], []);
            var first = store.Refresh(force: true);
            (await request.NextClaude()).Reply.SetResult(Snapshot(Now));
            await first;

            clock.Set(Now.AddSeconds(19));
            await store.SetAccounts([own, local], []);
            var recent = store.Refresh(force: true);
            var read = await request.NextClaude();
            Assert.Equal(local.LocalPath, read.SharedFolder);
            read.Reply.SetResult(Snapshot(clock.GetUtcNow()));
            await recent.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(request.HasClaudeCall);
            Assert.Equal(Now, Assert.IsType<AccountState.Ok>(store.States[own.Id]).Snapshot.FetchedAt);

            clock.Set(Now.AddSeconds(20));
            var older = store.Refresh(force: true);
            var checkedFolders = new List<string?>();
            for (int i = 0; i < 2; i++)
            {
                read = await request.NextClaude();
                checkedFolders.Add(read.SharedFolder);
                read.Reply.SetResult(Snapshot(clock.GetUtcNow()));
            }
            await older;
            Assert.Contains(null, checkedFolders);
            Assert.Contains(local.LocalPath, checkedFolders);
        }
        finally { await store.Stop(); }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task CommandRefreshWaitsForGemini(bool startsCheck, bool timesOut) => OneThread.Run(async () =>
    {
        using var dirs = new TestDirs();
        var home = dirs.Home();
        var clock = new TestClock(Now);
        var request = new Requests();
        var store = new AppStore(home, request, request, new MemorySecrets(), clock, () => [], _ => null) { Loaded = true };
        var account = new Account { Name = "Gemini example", Kind = new AccountKind.Remote(), Provider = Provider.Gemini };
        var host = store.Commands("1");
        var call = new CommandCall(["refresh", "--wait", "--json"], null, home.UserHome);
        try
        {
            await store.SetAccounts([account], []);
            if (!startsCheck) await store.Refresh(force: true);
            var waiting = host.Run(call);
            var gemini = await request.NextGemini();
            await Until(() => !store.IsRefreshing);
            Assert.False(waiting.IsCompleted);
            if (timesOut)
            {
                clock.Advance(TimeSpan.FromSeconds(89));
                await Task.Yield();
                Assert.False(waiting.IsCompleted);
                clock.Advance(TimeSpan.FromSeconds(1));
            }
            else gemini.SetResult(Snapshot(Now));
            var answer = await waiting.WaitAsync(TestTimeout);
            Assert.True(answer.Exit == 0, answer.Err);
            var result = Json.Parse(answer.Out);
            Assert.Equal(startsCheck, Json.Bool(result, "started"));
            Assert.Equal(timesOut ? "still-checking" : startsCheck ? null : "already-running", Json.Str(result, "reason"));
            if (timesOut)
            {
                var text = host.Run(call with { Args = ["refresh", "--wait"] });
                clock.Advance(TimeSpan.FromSeconds(90));
                Assert.Equal("The check is not finished yet.\n", (await text.WaitAsync(TestTimeout)).Out);
                Assert.False(gemini.Task.IsCompleted);
            }
            else Assert.IsType<AccountState.Ok>(store.States[account.Id]);
        }
        finally { await store.Stop(); }
    });
}
