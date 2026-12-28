namespace AgentsMonitor;

/// <param name="onFault">A channel that failed; the others go on.</param>
public sealed class AlertDelivery(Func<Settings> settings, IAlertChannels channels, NtfySender ntfy, Action<Exception>? onFault = null)
{
    public int Deliver(Seq<Alert> alerts, Account account)
        => Deliver(alerts, account, out _, out _);

    /// <summary>Channel counts are attempts, so a failed notification or push still counts once.</summary>
    public int Deliver(Seq<Alert> alerts, Account account, out int desktop, out int phone)
    {
        desktop = phone = 0;
        if (alerts.Count == 0) return 0;

        var current = settings();
        var sent = 0;
        foreach (var alert in alerts)
        {
            var popUp = account.DesktopAlerts && current.ToastEnabled;
            var delivered = account.DesktopAlerts;
            if (account.NtfyEnabled)
            {
                var topic = account.NtfyTopicOverride is { Length: > 0 } custom ? custom : current.NtfyDefaultTopic;
                if (topic.Length != 0)
                {
                    _ = ntfy.Send(alert, current.NtfyServer, topic);
                    phone++;
                    delivered = true;
                }
            }
            if (popUp) PopUp(alert, current.SoundEnabled);
            else if (account.DesktopAlerts) Try(() => channels.Notify(alert, banner: true));
            if (account.DesktopAlerts) desktop++;
            if (delivered) sent++;
        }
        return sent;
    }

    private void PopUp(Alert alert, bool sound)
    {
        var completed = false;
        if (!Try(() => channels.PopUp(alert, sound, Complete))) Complete(false);

        void Complete(bool shown)
        {
            if (completed) return;
            completed = true;
            Try(() => channels.Notify(alert, banner: !shown));
        }
    }

    private bool Try(Action channel)
    {
        // The alert already counts as announced: a fault here must not take the other channels and alerts with it.
        try { channel(); return true; }
        catch (Exception e) { onFault?.Invoke(e); return false; }
    }
}
