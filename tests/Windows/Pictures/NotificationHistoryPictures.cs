using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AgentsMonitor.App;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class NotificationHistoryPictures
{
    [Fact]
    public Task WindowEmptyAndRetentionInLightAndDark() => WpfHost.Run(async () =>
    {
        var folder = Environment.GetEnvironmentVariable("SCREENS_DIR") ?? Path.Combine(Path.GetTempPath(), "agents-monitor-screens");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var dark in new[] { false, true })
            {
                PDLook.Use(dark);
                var mode = dark ? "dark" : "light";
                await DrawHistory("notification-history", empty: false);
                await DrawHistory("notification-history-empty", empty: true);

                var history = new NoticeHistory(null);
                var older = DateTimeOffset.UtcNow.AddDays(-4);
                for (var i = 0; i < 12; i++)
                    history.Present(new() { Kind = "limit", Title = "Studio — Session", Place = "82% used" }, at: older);
                var setting = new NoticeDaysSetting(7, (days, now) => Task.FromResult(history.Count(days, now)), (_, _) => Task.FromResult<string?>(null));
                // Ask for a smaller value through the control's normal request, without a focused desktop window.
                var request = typeof(NoticeDaysSetting).GetMethod("Request", BindingFlags.NonPublic | BindingFlags.Instance)!;
                await (Task)request.Invoke(setting, [3])!;
                Assert.Equal(7, setting.Value);
                var question = Assert.IsType<PDStack>(Assert.IsType<Border>(setting.Children[1]).Child);
                Assert.Collection(question.Children.Cast<UIElement>(),
                    text => Assert.Equal("Keeping history for 3 days will delete 12 entries.", Assert.IsAssignableFrom<TextBlock>(text).Text),
                    actions => Assert.Contains(Assert.IsType<PDFlow>(actions).Children.OfType<PDButton>(),
                        button => AutomationProperties.GetName(button) == "Delete 12 Entries"));
                PDPicture.Save(new PDPane(NotificationHistory.RetentionGroup(setting)),
                    Path.Combine(folder, $"notification-history-retention-{mode}.png"), 560, 235, title: "Agents Monitor Settings");

                async Task DrawHistory(string name, bool empty)
                {
                    var (page, feed) = GuideSamples.HistorySample(empty);
                    feed.Reload();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (feed.Loading) await Task.Delay(10, timeout.Token);
                    Assert.Equal(empty ? 0 : 4, feed.Loaded.Entries.Count);
                    PDPicture.Save(page, Path.Combine(folder, $"{name}-{mode}.png"), 510, 680, title: NotificationHistory.Title);
                }
            }
        }
        finally { PDLook.Use(false); }
    });
}
