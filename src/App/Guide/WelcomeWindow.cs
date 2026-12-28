using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadinaDesign;
using static PadinaDesign.PD;

namespace AgentsMonitor.App;

/// <summary>Opens by itself on the first start, and from Settings, About.</summary>
internal static class WelcomeWindow
{
    internal const double Width = 460;
    private static PDWindow? window;
    public static bool IsShowing => window?.IsVisible == true;

    public static void Show(Shell shell)
    {
        if (window is { } open)
        {
            open.Bring();
            return;
        }

        shell.ClosePanel();
        shell.Kit.MakeWay();
        var content = Content(new StartWithWindowsToggle(shell), shell.Support, () =>
        {
            shell.OpenSettings();
            window?.Close();
        }, () => window?.Close());
        var welcome = window = new PDWindow("Welcome", content, Width);
        welcome.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            welcome.Close();
        };
        welcome.Closed += (_, _) => window = null;
        welcome.Bring();
    }

    internal static FrameworkElement Content(FrameworkElement startup, Action support, Action settings, Action done)
    {
        var icon = new Image { Source = PDLook.AppIcon, Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top }.Margin(0, 0, 12);
        return V(16,
            Fill(V(4, Said("Welcome to Agents Monitor", PDFont.Sentence, wrap: true),
                Detail("Claude Code and Codex stop mid-task when a session or weekly limit runs out. Agents Monitor shows how much of each limit your accounts have used and warns you before that happens.")), left: icon),
            Row("\uE737", "Agents Monitor lives in the tray.",
                "The marks and number show your accounts’ usage. Click the icon for limit bars, reset times and graphs, and for Settings."),
            Row(PDGlyph.Bell, "It warns you before a limit runs out.",
                "At 80% and again at 95% (change both in Settings › Alerts): a notification and an on-screen toast with sound, or an ntfy push to your phone."),
            Row(PDGlyph.People, "Your accounts are found for you.",
                "Claude Code and Codex logins on this PC are added automatically and read only to ask each provider for your usage. Add more, and Gemini, in Settings › Accounts."),
            Row("\uE897", "Icon missing?",
                "New icons hide behind the ^ arrow at the corner of the taskbar. Drag the icon out, or go to Windows Settings › Personalization › Taskbar. Opening Agents Monitor again from the Start menu opens Settings."),
            new PDGroup("", startup),
            new PDGroup("", new PDLine("Free and open source",
                "If Agents Monitor saves you time, a coffee on Ko-fi keeps the next one coming.",
                new PDButton("Support on Ko-fi ☕", support, "Open ko-fi.com in the browser"))),
            Fill(new Border(), left: new PDButton("Open Settings", settings, "Accounts, alerts and the look"),
                right: new PDButton("Done", done, "Close (Enter)", PDButtonKind.Filled).Default()))
            .Margin(24, 24, 24, 24);
    }

    private static FrameworkElement Row(string glyph, string title, string detail)
    {
        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), VerticalAlignment = VerticalAlignment.Top,
            Child = Icon(glyph, 16, PDColor.RoleInk(PDRole.News))
        }.Color(Border.BackgroundProperty, PDColor.RolePill(PDRole.News)).Margin(0, 0, 12);
        return Fill(V(2, Said(title, PDFont.Title, wrap: true), Detail(detail)), left: badge);
    }

    private static TextBlock Detail(string words) => Said(words, PDFont.Body, PDColor.SecondaryInk, wrap: true);
}
