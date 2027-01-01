using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace AgentsMonitor.App;

internal static class AboutPage
{
    private static readonly Uri Source = new("https://github.com/roypadina/AgentsMonitor-Windows");

    public static UIElement Build(AppStore store, Shell shell)
    {
        var assembly = typeof(AboutPage).Assembly;
        var version = shell.Kit.App.Version;
        var author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company;
        var icon = new Border
        {
            Background = new ImageBrush(PDLook.AppIcon) { Stretch = Stretch.Uniform },
            Width = 64,
            Height = 64
        };
        var description = Text("I'm a software engineer from Israel who builds small, focused tools to fix the little annoyances in my own day — then shares them free and open source.",
            PDFont.Body, wrap: true);
        description.TextAlignment = TextAlignment.Center;
        description.MaxWidth = 390;
        var updater = shell.Kit.Updater;
        var update = new PDButton("", () => UpdateMenu.Entry(updater).Run?.Invoke(), "");
        RefreshUpdate(updater.State);
        update.Loaded += (_, _) =>
        {
            updater.Changed += RefreshUpdate;
            RefreshUpdate(updater.State);
        };
        update.Unloaded += (_, _) => updater.Changed -= RefreshUpdate;

        var guides = Row(
            new PDButton("Welcome Guide…", () => WelcomeWindow.Show(shell), "The window from the first launch"),
            new PDButton("Agents Monitor Guide", () => shell.Kit.Guide.ShowTour(), "A short tour of the tray, the panel, alerts and accounts"),
            new PDButton("All Versions…", () => shell.OpenAddress(KitParts.ChangelogAddress), "Open the notes for every release"));
        var feedback = Row(
            new PDButton("Report a Bug", shell.ReportBug, "Open the bug report form"),
            new PDButton("Request a Feature", shell.RequestFeature, "Open the feature request form"));
        var project = Row(
            new PDButton("Support on Ko-fi ☕", shell.Support, "Open ko-fi.com in the browser", PDButtonKind.Filled),
            new PDButton("GitHub", () => shell.OpenAddress(Source), "Open the source code in the browser"),
            new PDButton("Contribute", () => shell.OpenAddress(new Uri(Source.AbsoluteUri + "/blob/main/CONTRIBUTING.md")), "How to help, on GitHub"));
        var content = V(10, icon,
            Center(Text("Agents Monitor", PDFont.Sentence)),
            Center(Text($"Version {version} · Beta", PDFont.Meta, PDColor.SecondaryInk)),
            Row(update), guides,
            Center(Text($"Made by {author}", PDFont.Title)),
            Center(description), feedback, project,
            Center(Text($"© {author} · MIT", PDFont.Meta, PDColor.SecondaryInk)));
        return new PDPane(new PDGroup("", new PDBlock(content.Margin(0, 15, 0, 14))));

        void RefreshUpdate(UpdateState _)
        {
            var command = UpdateMenu.Entry(updater);
            var ready = updater.OfferedVersion is not null;
            var tip = ready ? "Read the changes and install the update" : "Look for a newer version";
            update.Label(ready ? "What's New and Install…" : command.Title, command.Glyph);
            update.Tip(tip);
            AutomationProperties.SetHelpText(update, tip);
            update.IsEnabled = command.Enabled;
        }
    }

    private static PDFlow Row(params UIElement[] buttons) => new(8, buttons) { HorizontalAlignment = HorizontalAlignment.Center };

    private static TextBlock Center(TextBlock words)
    {
        words.TextAlignment = TextAlignment.Center;
        return words;
    }
}
