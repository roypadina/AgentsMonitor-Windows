using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class PopupPictures
{
    private static readonly Lazy<JsonElement[]> Recipes = new(() =>
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", "scenes.json")));
        return file.RootElement.GetProperty("pictures").EnumerateArray()
            .Where(p => p.GetProperty("name").GetString()!.StartsWith("popup-", StringComparison.Ordinal))
            .Select(p => p.Clone()).ToArray();
    });

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var picture in Recipes.Value) names.Add(picture.GetProperty("name").GetString()!);
            return names;
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public Task Popup(string name) => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var now = scene.Shell.Clock.GetUtcNow();
        var picture = Recipes.Value.Single(p => p.GetProperty("name").GetString() == name);
        var alerts = picture.GetProperty("alerts").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var hasOpen = picture.TryGetProperty("open", out var open);
        if (picture.GetProperty("view").GetString() == "group")
        {
            var expanded = hasOpen ? open.EnumerateArray().First().GetString() : null;
            var entries = alerts.Reverse().Select(id => (Id: id, Alert: Scenes.Alert(id))).ToArray();
            var level = entries.Any(e => e.Alert.Case == AlertCase.Critical) ? AlertCase.Critical : AlertCase.Warning;
            WpfHost.Save(name, () => new Border
            {
                Padding = new Thickness(16),
                Child = PDPopupGroup.MakeContent("", entries.Select(e => PopupStyles.Row(e.Alert, now, e.Id == expanded, copy: () => { })),
                    count => PopupStyles.Count(count, level), PopupStyles.BlockWords),
            }, PopupStyles.NoticeWidth + 32);
            return;
        }

        var alert = Scenes.Alert(alerts[0]);
        var style = AgentsMonitor.Names.Parse<PopupStyle>(picture.GetProperty("style").GetString()!)!.Value;
        if (style == PopupStyle.Meter)
            WpfHost.Save(name, () => PDPopup.MakeContent(PopupStyles.Single(alert, style, now, () => { })), PopupStyles.NoticeWidth);
        else
            WpfHost.Save(name, () => new Border
            {
                Padding = new Thickness(24, 0, 24, 0), VerticalAlignment = VerticalAlignment.Top,
                Child = PDPopup.MakeContent(PopupStyles.Single(alert, style, now, () => { }), expanded: hasOpen),
            }, PopupStyles.NoticeWidth + 48, style == PopupStyle.Capsule ? 359 : 369);
    });

    [Theory]
    [InlineData("meter")]
    [InlineData("hairline")]
    [InlineData("capsule")]
    [InlineData("island")]
    public Task LongTitle(string look) => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var now = scene.Shell.Clock.GetUtcNow();
        var alert = new Alert(Guid.Empty, "Workshop", "session",
            "Workshop — Overnight indexing and document processing for the spring catalogue and its archive", "85% used",
            AlertLevel.Warning, new(85, 80, now.AddHours(2)));
        var style = AgentsMonitor.Names.Parse<PopupStyle>(look)!.Value;
        WpfHost.Save($"popup-long-{look}", () => PDPopup.MakeContent(PopupStyles.Single(alert, style, now, () => { })), PopupStyles.NoticeWidth);
    });

    [Theory]
    [InlineData("meter")]
    [InlineData("hairline")]
    [InlineData("capsule")]
    [InlineData("island")]
    public Task SingleWithSnooze(string look) => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var now = scene.Shell.Clock.GetUtcNow();
        var alert = new Alert(Guid.Empty, "Workshop", "session", "Workshop — Session", "85% used",
            AlertLevel.Warning, new(85, 80, now.AddHours(2)));
        var style = AgentsMonitor.Names.Parse<PopupStyle>(look)!.Value;

        WpfHost.Save($"popup-snooze-{look}", () => PDPopup.MakeContent(
            PopupStyles.Single(alert, style, now, () => { }, GuideSamples.SampleSnooze()), expanded: true), PopupStyles.NoticeWidth);
    });

    [Fact]
    public Task GroupWithSnooze() => WpfHost.Run(() =>
    {
        WpfHost.Save("popup-snooze-group", GuideSamples.Alerts, PopupStyles.NoticeWidth + 32);
    });

    [Fact]
    public Task MeterLeavesRoomForTheValueBesideAnUnbrokenTitle() => WpfHost.Run(() =>
    {
        var now = DateTimeOffset.UnixEpoch;
        var alert = new Alert(Guid.Empty, "Workshop", "session", new string('W', 90), "100% used",
            AlertLevel.Critical, new(100, 95, now.AddHours(2)));
        var content = PopupStyles.Single(alert, PopupStyle.Meter, now);
        var meter = Assert.IsType<PDStack>(content.Body);
        var line = Assert.IsType<DockPanel>(meter.Children[0]);
        var value = Assert.IsType<TextBlock>(line.Children[0]);
        var title = Assert.IsAssignableFrom<TextBlock>(line.Children[1]);
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        value.Measure(unconstrained);
        var valueWidth = value.DesiredSize.Width;
        title.Measure(unconstrained);
        var oneLineHeight = title.DesiredSize.Height;

        var view = PDPopup.MakeContent(content);
        view.Measure(new Size(PopupStyles.NoticeWidth, double.PositiveInfinity));
        view.Arrange(new Rect(new Size(PopupStyles.NoticeWidth, view.DesiredSize.Height)));

        Assert.True(title.ActualHeight > oneLineHeight);
        Assert.Equal(TextTrimming.None, title.TextTrimming);
        Assert.True(value.ActualWidth >= valueWidth - 1);
        Assert.True(value.TranslatePoint(new Point(value.ActualWidth, 0), view).X <= PopupStyles.NoticeWidth);
    });
}
