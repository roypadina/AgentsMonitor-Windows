using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AgentsMonitor.App;

namespace AgentsMonitor.Tests;

public sealed class PanelPictures
{
    public static TheoryData<string, string, bool, bool> Pictures()
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", "scenes.json")));
        var cases = new TheoryData<string, string, bool, bool>();
        foreach (var picture in file.RootElement.GetProperty("pictures").EnumerateArray())
        {
            var name = picture.GetProperty("name").GetString()!;
            if (!name.StartsWith("panel-", StringComparison.Ordinal) || name == "panel-totals" ||
                name.StartsWith("panel-key-", StringComparison.Ordinal) || name.StartsWith("panel-keys-", StringComparison.Ordinal))
                continue;
            var scrolls = picture.TryGetProperty("scrolls", out var value) && value.GetBoolean();
            cases.Add(name, picture.GetProperty("scene").GetString()!, picture.GetProperty("view").GetString() == "more", scrolls);
        }
        return cases;
    }

    /// <summary>Two names that differ only at the end are both whole; a longer one keeps its end.</summary>
    [Fact]
    public Task NamesWithTheSameStartCanBeToldApart() => WpfHost.Run(async () =>
    {
        using var s = Scenes.Load("main");
        string[] names = ["sample-claude-1", "sample-claude-2", "sample-claude-for-the-first-team-3"];
        await s.Store.SetAccounts(s.Store.Accounts.Take(3).Select((account, i) => account with { Name = names[i] }).ToSeq(), []);
        FrameworkElement Page() => new PanelView(s.Store, s.Shell, s.State, capped: false);
        WpfHost.Save("panel-names-with-the-same-start", Page, s.Store.Settings.Look.PopoverWidth);
        var page = Page();
        page.Measure(new(s.Store.Settings.Look.PopoverWidth, double.PositiveInfinity));
        page.Arrange(new(page.DesiredSize));
        var said = LiveFocus.Descendants(page).OfType<TextBlock>().Where(t => t.ActualWidth > 0).Select(t => t.Text).ToArray();
        Assert.Contains(names[0], said);
        Assert.Contains(names[1], said);
        Assert.Contains(said, text => text.StartsWith("sample", StringComparison.Ordinal) && text.Contains('…') && text.EndsWith("-3", StringComparison.Ordinal));
    });

    [Theory, MemberData(nameof(Pictures))]
    public Task SavesPanel(string name, string scene, bool more, bool scrolls) => WpfHost.Run(() =>
    {
        using var s = Scenes.Load(scene);
        if (more) s.State.Page = PanelPage.More;
        WpfHost.Save(name, () => new PanelView(s.Store, s.Shell, s.State, capped: scrolls), s.Store.Settings.Look.PopoverWidth);
    });
}
