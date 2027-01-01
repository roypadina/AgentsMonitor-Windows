namespace AgentsMonitor;

/// <param name="onFault">A channel that failed; the others go on.</param>
public sealed class AlertDelivery(Func<Settings> settings, IAlertChannels channels, NtfySender ntfy, Action<Exception>? onFault = null)
{
    public int Deliver(Seq<Alert> alerts, Account account)
        => Deliver(alerts, account, out _, out _);

    /// <summary>Channel counts are attempts, so a failed notification or push still counts once.</summary>
    public int Deliver(Seq<Alert> alerts, Account account, out int desktop, out int phone,
        Func<Alert, IAlertDeliveryNotice?>? record = null)
    {
        desktop = phone = 0;
        if (alerts.Count == 0) return 0;

        var current = settings();
        var sent = 0;
        foreach (var alert in alerts)
        {
            var popUp = account.DesktopAlerts && current.ToastEnabled;
            var topic = account.NtfyEnabled
                ? account.NtfyTopicOverride is { Length: > 0 } custom ? custom : current.NtfyDefaultTopic
                : "";
            var delivered = account.DesktopAlerts || topic.Length != 0;
            IAlertDeliveryNotice? notice = null;
            if (delivered)
            {
                try { notice = record?.Invoke(alert); }
                catch (Exception) { }  // A history observer cannot prevent any channel from running.
            }
            if (topic.Length != 0)
            {
                Action<bool>? result = notice is null ? null : notice.Phone;
                _ = ntfy.Send(alert, current.NtfyServer, topic, result);
                phone++;
            }
            if (popUp) PopUp(alert, current.SoundEnabled, notice);
            else if (account.DesktopAlerts) Notify(alert, banner: true, notice);
            if (account.DesktopAlerts) desktop++;
            if (delivered) sent++;
        }
        return sent;
    }

    private void PopUp(Alert alert, bool sound, IAlertDeliveryNotice? notice)
    {
        var completed = false;
        if (!Try(() => channels.PopUp(alert, sound, Complete, notice))) Complete(false);

        void Complete(bool shown)
        {
            if (completed) return;
            completed = true;
            Notify(alert, banner: !shown, notice);
        }
    }

    private void Notify(Alert alert, bool banner, IAlertDeliveryNotice? notice)
    {
        var accepted = false;
        Try(() => accepted = channels.Notify(alert, banner, notice));
        if (!banner || notice is null) return;
        try { notice.Windows(accepted); }
        catch (Exception) { }
    }

    private bool Try(Action channel)
    {
        // The alert already counts as announced: a fault here must not take the other channels and alerts with it.
        try { channel(); return true; }
        catch (Exception e) { onFault?.Invoke(e); return false; }
    }
}
