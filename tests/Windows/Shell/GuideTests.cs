using System.Diagnostics.Tracing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentsMonitor.App;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

// Counts the requests of the whole process, so it never runs beside the tests that send one.
[Collection("Requests")]
public sealed class GuideTests
{
    [Fact]
    public void TourCopyMatchesTheMacOrder()
    {
        var tour = GuidePages.Tour;
        Assert.Equal(MacIds(), tour.Select(page => page.Id));
        Assert.Equal(tour.Count, tour.Select(page => page.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(tour, page =>
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Title));
            Assert.False(string.IsNullOrWhiteSpace(page.Text));
            Assert.False(string.IsNullOrWhiteSpace(page.Picture));
            Assert.Equal(page.Id == "notification-history" ? "1.28.0" : "1.0", page.Introduced);
            if (page.Id == "alert-style")
            {
                Assert.Equal("1.28.0", page.Updated);
                Assert.Equal("Drag alerts to move them, or choose Snooze.", page.Changed);
            }
            else
            {
                Assert.Null(page.Updated);
                Assert.Null(page.Changed);
            }
        });

    }

    [Fact]
    public void NewsIncludesCopyForAgent()
    {
        Assert.InRange(GuidePages.News.Count, 1, 12);
        var page = Assert.Single(GuidePages.News, page => page.Id == "copy-for-agent");
        Assert.Equal("1.28.0", page.Introduced);
        Assert.Contains(GuidePages.Tour, tour => tour.Id == page.ShowInGuide);
    }

    [Fact]
    public void NewsIncludesUpdateNoticesAndTheAppEmbedsItsChangelog()
    {
        Assert.Empty(GuideRules.Check(GuidePages.Tour, GuidePages.News));
        var page = Assert.Single(GuidePages.News, page => page.Id == "update-notices");
        Assert.Equal("1.28.0", page.Introduced);
        Assert.Contains("Settings › General", page.Text, StringComparison.Ordinal);
        var changelog = KitParts.ReadChangelog();
        Assert.Contains("## [Unreleased]", changelog, StringComparison.Ordinal);
        Assert.Contains("Drag alert pop-ups", changelog, StringComparison.Ordinal);
    }

    [Fact]
    public Task GuideArtDrawsTwiceWithoutRequestsOrFiles() => WpfHost.Run(async () =>
    {
        using var requests = new Requests();
        var folders = SampleFolders();
        try
        {
            foreach (var page in GuidePages.Tour.Concat(GuidePages.News))
            {
                PDLook.Use(false);
                var light = page.Art();
                await Draw(light);
                PDLook.Use(true);
                var dark = page.Art();
                Assert.NotSame(light, dark);
                await Draw(dark);
            }
        }
        finally { PDLook.Use(false); }

        Assert.Equal(0, requests.Started);
        Assert.Equal(folders, SampleFolders());
    });

    private static async Task Draw(FrameworkElement art)
    {
        Assert.False(art.IsHitTestVisible);
        Assert.False(art.Focusable);
        Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(art));

        var frame = new Border { Width = 510, Height = 248, Child = art };
        using var source = new HwndSource(new HwndSourceParameters("guide-test")
        {
            Width = 510, Height = 248, WindowStyle = unchecked((int)0x80000000),
            PositionX = -32000, PositionY = -32000,
        }) { RootVisual = frame };
        var size = new Size(frame.Width, frame.Height);
        frame.Measure(size);
        frame.Arrange(new Rect(size));
        await WpfHost.Settle();
        frame.UpdateLayout();
        Assert.InRange(art.ActualWidth, 1, frame.Width);
        Assert.InRange(art.ActualHeight, 1, frame.Height);
        var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(frame);
        var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
        picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
        Assert.Contains(pixels, value => value > 0);
    }

    private static string[] SampleFolders() => Directory.GetFileSystemEntries(Path.GetTempPath(), GuideSamples.FolderPrefix + "*").Order().ToArray();

    private static string[] MacIds()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "external", "AgentsMonitor", "AgentsMonitor", "GuideContent.swift");
            if (File.Exists(path))
                return Regex.Matches(File.ReadAllText(path), "GuidePage\\(tour: \"([^\"]+)\"")
                    .Select(match => match.Groups[1].Value).ToArray();
        }
        return ["menu-bar", "popover", "graphs", "alerts", "alert-style", "notification-history", "accounts", "account-file", "api-spend", "menu"];
    }

    private sealed class Requests : EventListener
    {
        private int started;
        public int Started => Volatile.Read(ref started);

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Net.Http") EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName == "RequestStart")
                Interlocked.Increment(ref started);
        }
    }
}
