using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using AgentsMonitor.App;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class WelcomeRoomTests
{
    // 1920x1080 without the taskbar at 100, 125, 150 and 175 %.
    private static readonly (string Name, Rect Room)[] Screens =
        [("100", new(0, 0, 1920, 1032)), ("125", new(0, 0, 1536, 816)), ("150", new(0, 0, 1280, 672)), ("175", new(0, 0, 1097, 569))];

    [Fact]
    public Task WelcomeKeepsItsButtonsInView() => WpfHost.Run(async () =>
    {
        var app = new KitApp
        {
            Name = "Agents Monitor", Slug = KitParts.Slug, Version = "1.0.0", DataFolder = "",
            Repo = new(KitParts.Repository), FeedbackEndpoint = new("https://relay.invalid/"),
        };
        var folder = Environment.GetEnvironmentVariable("SCREENS_DIR") ?? Path.Combine(Path.GetTempPath(), "agents-monitor-screens");
        Directory.CreateDirectory(folder);
        foreach (var dark in new[] { false, true })
        foreach (var (screen, room) in Screens)
        {
            PDLook.Use(dark);
            PDScreen.MadeUp = room;
            PDWindow? window = null;
            try
            {
                var usage = new UsageData(app, new KitStore(null), 1, () => new(false, false, false));
                window = WelcomeWindow.Create(new PDToggle("Start with Windows", false, _ => { }), usage, () => { }, () => { });
                window.ShowActivated = false;
                window.Show();
                for (var i = 0; i < 3; i++)
                {
                    window.UpdateLayout();
                    await WpfHost.Settle();
                }
                var outer = (ScrollViewer)window.Content;
                Assert.True(outer.ScrollableHeight <= 0.5, $"{screen}: the whole window scrolls by {outer.ScrollableHeight}");
                Assert.Empty(PDScreen.Unreachable(window));
                var sheet = (DockPanel)((Border)outer.Content).Child;
                var buttons = (FrameworkElement)sheet.Children[0];
                var at = buttons.TransformToAncestor(outer).TransformBounds(new Rect(buttons.RenderSize));
                Assert.Contains("Share anonymous usage data", Names(buttons));
                Assert.True(at.Top >= 0 && at.Bottom <= outer.ActualHeight + 0.5, $"{screen}: buttons at {at} in {outer.ActualHeight}");
                if (screen != "125") continue;
                var (width, height, title) = (window.Width, window.Height, window.Title);
                window.Content = null;
                PDPicture.Save(outer, Path.Combine(folder, $"room-125-welcome-{(dark ? "dark" : "light")}.png"), width, height, 1.25, title, rounded: true);
            }
            finally
            {
                window?.Close();
                PDScreen.MadeUp = null;
                PDLook.Use(false);
            }
        }
    });

    private static IEnumerable<string> Names(DependencyObject from) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(from))
        .Select(i => VisualTreeHelper.GetChild(from, i))
        .SelectMany(child => Names(child).Prepend(AutomationProperties.GetName(child)));

    [Fact]
    public Task AnAutomationToggleSavesAndACodeChangeDoesNot() => WpfHost.Run(() =>
    {
        var saved = new List<bool>();
        var box = KeySettingsControls.Check("New keys: Show", false, saved.Add);
        var toggle = (IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!;
        toggle.Toggle();
        toggle.Toggle();
        box.IsChecked = true;
        Assert.Equal([true, false], saved);
    });
}
