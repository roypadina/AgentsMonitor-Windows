using System.Windows;
using System.Windows.Controls;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class GuidePictures
{
    // GuideView is internal to PadinaKit. Use the same page width and picture frame here.
    private const double PageWidth = 560, PictureHeight = 250;

    public static TheoryData<string> Ids => new(GuidePages.Tour.Select(page => page.Id));

    [Theory]
    [MemberData(nameof(Ids))]
    public Task Picture(string id) => WpfHost.Run(() =>
    {
        var page = GuidePages.Tour.Single(page => page.Id == id);
        WpfHost.Save("guide-" + id, () => new Border
        {
            Child = page.Art(), Margin = new Thickness(24, 24, 24, 0), Height = PictureHeight,
            CornerRadius = new CornerRadius(PDRadius.Group), BorderThickness = new Thickness(1), ClipToBounds = true,
        }.Color(Border.BackgroundProperty, PDColor.Hero).Color(Border.BorderBrushProperty, PDColor.Stroke), PageWidth);
    });

    [Fact]
    public Task Welcome() => WpfHost.Run(() =>
        WpfHost.Save("welcome", () => WelcomeWindow.Content(new PDToggle("Start with Windows", false, _ => { }),
            () => { }, () => { }, () => { }), WelcomeWindow.Width));
}
