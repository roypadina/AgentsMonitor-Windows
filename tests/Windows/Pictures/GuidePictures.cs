using System.Reflection;
using System.Windows;
using AgentsMonitor.App;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class GuidePictures
{
    public static TheoryData<string> Ids => new(GuidePages.Tour.Concat(GuidePages.News).Select(page => page.Id).Distinct(StringComparer.Ordinal));

    /// <summary>The whole page as the user sees it: the text has to fit too.</summary>
    [Theory]
    [MemberData(nameof(Ids))]
    public Task Page(string id) => WpfHost.Run(() =>
    {
        var pages = GuidePages.News.Any(page => page.Id == id) ? GuidePages.News : GuidePages.Tour;
        WpfHost.Save("guide-" + id, () => View(pages, id), 560, 560);
    });

    [Fact]
    public Task Welcome() => WpfHost.Run(() =>
    {
        var app = new KitApp
        {
            Name = "Agents Monitor", Slug = KitParts.Slug, Version = "1.26.0", DataFolder = "",
            Repo = new(KitParts.Repository), FeedbackEndpoint = new("https://relay.invalid/"),
        };
        var usage = new UsageData(app, new KitStore(null), 1, () => new(null, false, false), KitApps.UninstallKeys);
        WpfHost.Save("welcome", () => WelcomeWindow.Content(new PDToggle("Start with Windows", false, _ => { }),
            usage, () => { }, () => { }, () => { }), WelcomeWindow.Width);
    });

    // The kit shows its view only in its own window.
    private static FrameworkElement View(IReadOnlyList<GuidePage> pages, string id)
    {
        var kit = typeof(Guide).Assembly;
        var labels = Array.CreateInstance(kit.GetType("PadinaKit.GuideLabel", throwOnError: true)!, pages.Count);
        for (var i = 0; i < pages.Count; i++)
            labels.SetValue(Activator.CreateInstance(labels.GetType().GetElementType()!, Any, null, [null, null], null), i);
        return (FrameworkElement)Activator.CreateInstance(kit.GetType("PadinaKit.GuideView", throwOnError: true)!, Any, null,
            ["Agents Monitor", pages, labels, pages.ToList().FindIndex(p => p.Id == id), false, (Action)(() => { }), (Action<string>)(_ => { }), null], null)!;
    }

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
}
