namespace AgentsMonitor.Tests;

public sealed class AlertDeliveryCountTests
{
    [Theory]
    [InlineData(false, false, "", "", 0, 0)]
    [InlineData(true, false, "default-room", "", 1, 0)]
    [InlineData(false, true, "", "", 0, 0)]
    [InlineData(false, true, "default-room", "", 0, 1)]
    [InlineData(true, true, "", "override-room", 1, 1)]
    public async Task CountsAttemptsPerChannelAndOneAlertAcrossChannels(bool desktop, bool phone, string defaultTopic,
        string overrideTopic, int desktopCount, int phoneCount)
    {
        var settings = new Settings { NtfyServer = "https://push.example.invalid", NtfyDefaultTopic = defaultTopic, ToastEnabled = true };
        var account = new Account
        {
            Name = "Fixture", Kind = new AccountKind.Remote(), DesktopAlerts = desktop, NtfyEnabled = phone, NtfyTopicOverride = overrideTopic,
        };
        var alert = new Alert(account.Id, account.Name, "warning", "Usage", "Check usage.", AlertLevel.Warning);
        var handler = new ClientHandler(_ => ClientHandler.Reply(403));
        using var ntfy = new NtfySender(new MemorySecrets(), new TestClock(DateTimeOffset.UnixEpoch), handler);
        var delivery = new AlertDelivery(() => settings, new Channels(), ntfy);

        Assert.Equal(0, delivery.Deliver([], account, out var emptyDesktop, out var emptyPhone));
        Assert.Equal((0, 0), (emptyDesktop, emptyPhone));
        Assert.Equal(2 * Math.Max(desktopCount, phoneCount), delivery.Deliver([alert, alert], account, out var desktops, out var phones));
        Assert.Equal((2 * desktopCount, 2 * phoneCount), (desktops, phones));
        await ntfy.Finish().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(phones, handler.Requests.Length);
    }

    private sealed class Channels : IAlertChannels
    {
        public void PopUp(Alert alert, bool sound, Action<bool> completed) => completed(true);
        public void Notify(Alert alert, bool banner) => throw new InvalidOperationException("Fixture notification failure.");
    }
}
