using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using PadinaDesign;

namespace AgentsMonitor.App;

internal static class PopupCopy
{
    internal const string Label = "Copy for Agent";
    internal const string Tip = "Copy a prompt for an agent session that is already running";
    private const string Copied = "Copied. Paste it into an agent's session.";

    internal static Action? Offer(Alert alert, DateTimeOffset shownAt, TimeProvider clock,
        Func<Alert, DateTimeOffset, DateTimeOffset, string?> prompt, Action<string> clipboard, Action? copied = null)
    {
        if (!CopyForAgent.Offers(alert)) return null;
        return OfferPrompt(() => prompt(alert, shownAt, clock.GetUtcNow()), clipboard, copied);
    }

    internal static Action OfferPrompt(Func<string?> prompt, Action<string> clipboard, Action? copied) => () =>
    {
        if (prompt() is not { } text) return;
        clipboard(text);
        copied?.Invoke();
    };

    internal static PDButton Button(Action copy)
    {
        var button = new PDButton(Label, () => { }, Tip, PDButtonKind.Plain, small: true, glyph: PDGlyph.Copy)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var run = Feedback(button, copy);
        button.Click += (_, e) => { e.Handled = true; run(); };
        return button;
    }

    private static Action Feedback(PDButton button, Action copy)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, button.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        var minWidth = button.MinWidth;
        timer.Tick += (_, _) => Reset();
        button.Unloaded += (_, _) => Reset();

        void Reset()
        {
            timer.Stop();
            button.MinWidth = minWidth;
            button.Label(Label, PDGlyph.Copy);
        }
        return () =>
        {
            try { copy(); }
            catch (ExternalException) { return; }  // The clipboard can be busy.
            // Keep the space the longer label already had.
            button.MinWidth = Math.Max(minWidth, button.ActualWidth);
            button.Label("Copied", PDGlyph.Check);
            UIElementAutomationPeer.CreatePeerForElement(button)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, Copied, "copy-for-agent");
            timer.Stop();
            timer.Start();
        };
    }
}
