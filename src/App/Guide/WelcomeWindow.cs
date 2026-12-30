using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadinaDesign;
using PadinaKit;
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
        if (shell.IsEnding) return;
        if (window is { } open)
        {
            open.Bring();
            return;
        }

        shell.ClosePanel();
        shell.Kit.MakeWay();
        var welcome = window = Create(new StartWithWindowsToggle(shell), shell.Kit.Usage,
            shell.Support, () => shell.OpenSettings());
        welcome.Closed += (_, _) => window = null;
        welcome.Bring();
    }

    internal static PDWindow Create(FrameworkElement startup, UsageData usage, Action support, Action settings)
    {
        PDWindow welcome = null!;
        var content = Content(startup, usage, support, () =>
        {
            settings();
            welcome.Close();
        }, () => welcome.Close());
        welcome = new PDWindow("Welcome", content, Width);
        // The window scrolls as a whole when the screen is too low: the part above the buttons gives up that height instead.
        var outer = (ScrollViewer)welcome.Content;
        var body = ((DockPanel)content).Children.OfType<ScrollViewer>().Single();
        outer.ScrollChanged += (_, _) =>
        {
            if (outer.ScrollableHeight > 0.5) body.MaxHeight = Math.Max(0, body.ActualHeight - outer.ScrollableHeight);
        };
        welcome.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            welcome.Close();
        };
        welcome.Closed += (_, _) => usage.AwaitingWelcome = false;
        return welcome;
    }

    internal static FrameworkElement Content(FrameworkElement startup, UsageData usage, Action support, Action settings, Action done)
    {
        var icon = new Image { Source = PDLook.AppIcon, Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top }.Margin(0, 0, 12);
        var rows = V(16,
            Fill(V(4, Said("Welcome to Agents Monitor", PDFont.Sentence, wrap: true),
                Detail("Claude Code and Codex stop mid-task when a session or weekly limit runs out. Agents Monitor shows how much of each limit your accounts have used and warns you before that happens.")), left: icon),
            Row("\uE737", "Agents Monitor lives in the tray.",
                "The marks and number show your accounts’ usage. Click the icon for limit bars, reset times and graphs, and for Settings."),
            Row(PDGlyph.Bell, "It warns you before a limit runs out.",
                "At 80% and again at 95% (change both in Settings › Alerts): a notification and an on-screen toast with sound, or an ntfy push to your phone."),
            Row(PDGlyph.People, "Your accounts are found for you.",
                "Claude Code and Codex logins on this PC are added automatically and read only to ask each provider for your usage. Add more, and Gemini, in Settings › Accounts."),
            Row("\uE897", "Icon missing?",
                "New icons hide behind the ^ arrow at the corner of the taskbar. Drag the icon out, or go to Windows Settings › Personalization › Taskbar. While it runs, opening Agents Monitor again from the Start menu opens Settings."),
            new PDGroup("", new PDLine("Free and open source",
                "If Agents Monitor saves you time, a coffee on Ko-fi keeps the next one coming.",
                new PDButton("Support on Ko-fi ☕", support, "Open ko-fi.com in the browser"))),
            new PDGroup("", startup))
            .Margin(24, 24, 24, 16);
        // The usage switch stays with the buttons, under what scrolls: whoever can press one has had it on screen.
        var buttons = V(16, UsageSettings.WelcomeGroup(usage, "Settings › General › Usage Data"),
            Fill(new Border(), left: new PDButton("Open Settings", settings, "Accounts, alerts and the look"),
                right: new PDButton("Done", done, "Close (Enter)", PDButtonKind.Filled).Default())).Margin(24, 0, 24, 24);
        var body = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        // The buttons are docked first, so the keyboard's order has to be said.
        foreach (var (part, order) in new (FrameworkElement, int)[] { (body, 0), (buttons, 1) })
        {
            KeyboardNavigation.SetTabNavigation(part, KeyboardNavigationMode.Local);
            KeyboardNavigation.SetTabIndex(part, order);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        var sheet = new DockPanel();
        sheet.Children.Add(buttons);
        sheet.Children.Add(body);
        return sheet;
    }

    private static FrameworkElement Row(string glyph, string title, string detail)
    {
        return Fill(V(2, Said(title, PDFont.Title, wrap: true), Detail(detail)), left: new PDSign(PDRole.News, new PDIcon(glyph)).Margin(0, 0, 12));
    }

    private static TextBlock Detail(string words) => Said(words, PDFont.Body, PDColor.SecondaryInk, wrap: true);
}
