using System.IO;
using System.Windows;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

/// <summary>No window is larger than the free part of its screen, and nothing in it is cut off there.</summary>
public sealed class WindowRoomTests
{
    // Work areas without the taskbar: 1920x1080 at 100, 125, 150 and 200 %, and a small laptop at 100 and 125 %.
    private static readonly (string Name, Rect Room)[] Screens =
    [
        ("100", new(0, 0, 1920, 1032)), ("125", new(0, 0, 1536, 816)), ("150", new(0, 0, 1280, 672)), ("200", new(0, 0, 960, 492)),
        ("laptop", new(0, 0, 1366, 720)), ("laptop-125", new(0, 0, 1092.8, 566.4)),
    ];

    [Theory]
    [InlineData("Accounts")] [InlineData("OpenRouter")] [InlineData("Anthropic API")] [InlineData("API Keys")] [InlineData("Alerts")]
    [InlineData("Alert Style")] [InlineData("Appearance")] [InlineData("General")] [InlineData("About")]
    public Task SettingsWithThePlaceFromALargerScreen(string page) => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        OnEveryScreen("settings-" + page.ToLowerInvariant().Replace(' ', '-'), () =>
        {
            scene.Shell.Keep(SettingsWindow.PageKey, page);
            scene.Shell.Keep(SettingsWindow.PlaceKey, new SettingsWindow.Place(new Rect(345, 58, 860, 700), Maximized: false).Write());
            return new SettingsWindow(scene.Store, scene.Shell);
        });
    });

    /// <summary>Opens it on every screen. At 150 % it is drawn too, as large as it came out there.</summary>
    private static void OnEveryScreen(string name, Func<Window> make, Action<Window>? close = null)
    {
        foreach (var (screen, room) in Screens)
        {
            PDScreen.MadeUp = room;
            try
            {
                var window = make();
                window.ShowActivated = false;
                window.Show();
                var problems = PDScreen.Unreachable(window);
                var (width, height, title) = (window.Width, window.Height, window.Title);
                (close ?? (w => w.Close()))(window);
                Assert.True(problems.Count == 0, $"{name} at {screen}: {string.Join("; ", problems)}");
                if (screen != "150" || window.Content is not FrameworkElement page) continue;
                window.Content = null;
                var folder = Environment.GetEnvironmentVariable("SCREENS_DIR") ?? Path.Combine(Path.GetTempPath(), "agents-monitor-screens");
                Directory.CreateDirectory(folder);
                PDPicture.Save(page, Path.Combine(folder, $"room-150-{name}.png"), width, height, 1.5, title, rounded: true);
            }
            finally { PDScreen.MadeUp = null; }
        }
    }
}
