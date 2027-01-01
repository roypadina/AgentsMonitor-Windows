using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class PopupCopyTests
{
    [Theory]
    [InlineData("Meter")]
    [InlineData("Capsule")]
    [InlineData("Hairline")]
    [InlineData("Island")]
    public Task ActionsKeepTheAlertAndTheCardStillCloses(string look) => WpfHost.Run(async () =>
    {
        var style = Enum.Parse<PopupStyle>(look);
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        var queue = new PopupQueue(clock);
        int shown = 0, reads = 0;
        var alert = Alert();
        var entry = new PopupQueue.Entry(alert, style, sound: true, completed: _ => shown++);
        queue.Enqueue(entry);
        Assert.True(queue.Flush());
        var target = new PopupQueue.Shown(entry);
        var deadline = entry.Deadline;
        entry.Complete(shown: true);
        Assert.Single(queue.TakeSounds(target));

        string? copied = null;
        var copy = PopupCopy.Offer(alert, now, clock, (item, at, clicked) =>
        {
            reads++;
            Assert.Same(alert, item);
            Assert.Equal(now, at);
            Assert.Equal(now.AddDays(1), clicked);
            return "Prompt built when clicked";
        }, text => copied = text);
        PDPopup? popup = null;
        PDPopupCloseReason? closed = null;
        FrameworkElement? view = null;
        IEnumerable<PDMenuEntry?>? menu = null;
        var durations = new List<TimeSpan>();
        var snooze = PopupStyles.SnoozeButton(durations.Add, (_, entries) => menu = entries);

        // Use the kit's picture layout so the real popup view and click handling can be
        // exercised without depending on Windows' notification settings.
        var offscreen = typeof(PDPopup).GetProperty("Offscreen", BindingFlags.Static | BindingFlags.NonPublic)!;
        Action<PDPopup, FrameworkElement, Rect> place = (_, content, _) => view = content;
        offscreen.SetValue(null, (new Rect(0, 0, 1200, 900), place));
        try
        {
            popup = PDPopup.Show(PopupStyles.Single(alert, style, now, copy, snooze), closed: reason => closed = reason);
            await WpfHost.Settle();
            Assert.NotNull(view);
            using var source = Host(view);
            await WpfHost.Settle();

            var button = Assert.Single(Buttons(view), button => Name(button) == "Copy for Agent");
            Assert.Equal(style != PopupStyle.Capsule, button.IsVisible);  // a closed Capsule keeps it for when it opens
            Assert.Same(snooze, Assert.Single(Buttons(view), button => Name(button) == "Snooze"));
            Assert.Equal(button.IsVisible, snooze.IsVisible);
            Press(snooze);
            Assert.NotNull(menu);
            Assert.Equal(["15 minutes", "1 hour", "4 hours"], menu.Select(item => item!.Title));
            foreach (var option in menu) option!.Run!();
            Assert.Equal([TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(4)], durations);
            Assert.Null(closed);
            Assert.Equal("Copy a prompt for an agent session that is already running", AutomationProperties.GetHelpText(button));
            Assert.Equal(0, reads);
            clock.Set(now.AddDays(1));
            Press(button);
            Assert.Equal("Copied", Name(button));
            Assert.Equal("Prompt built when clicked", copied);
            Assert.Equal(1, reads);
            Assert.Null(closed);
            Assert.Same(entry, Assert.Single(queue.Items));
            Assert.Equal(deadline, entry.Deadline);
            Assert.Equal(1, shown);
            Assert.Empty(queue.TakeSounds(target));

            view.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            view.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Assert.NotNull(closed);
        }
        finally
        {
            popup?.Close();
            offscreen.SetValue(null, null);
        }
    });

    [Fact]
    public Task OnlyAnOpenGroupRowOffersCopyAndSnoozeAndSamplesHaveNoAction() => WpfHost.Run(async () =>
    {
        var at = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(at);
        var clipboard = new List<string>();
        Action? Offer(Alert alert) => PopupCopy.Offer(alert, at, clock, (item, _, _) => item.Title, clipboard.Add);
        var first = Alert() with { Title = "First" };
        var second = Alert() with { Title = "Second" };
        int dismissed = 0;
        var snoozeFirst = GuideSamples.SampleSnooze();
        var snoozeSecond = GuideSamples.SampleSnooze();
        var group = PDPopupGroup.MakeContent("", [
            PopupStyles.Row(first, at, false, () => dismissed++, Offer(first), snoozeFirst),
            PopupStyles.Row(second, at, false, () => dismissed++, Offer(second), snoozeSecond)
        ], words: PopupStyles.BlockWords);
        using var source = Host(group);
        await WpfHost.Settle();

        Assert.Empty(VisibleCopies(group));
        Assert.False(snoozeFirst.IsVisible);
        Assert.False(snoozeSecond.IsVisible);
        Press(Buttons(group).Single(b => Name(b).StartsWith("Show details for First.", StringComparison.Ordinal)));
        Assert.True(snoozeFirst.IsVisible);
        Assert.False(snoozeSecond.IsVisible);
        Press(Assert.Single(VisibleCopies(group)));
        Assert.Equal(["First"], clipboard);
        Assert.Equal(0, dismissed);
        Assert.Equal(2, Buttons(group).Count(b => Name(b).StartsWith("Dismiss ", StringComparison.Ordinal) && Name(b) != "Dismiss All"));
        Press(Buttons(group).Single(b => Name(b).StartsWith("Show details for Second.", StringComparison.Ordinal)));
        Assert.False(snoozeFirst.IsVisible);
        Assert.True(snoozeSecond.IsVisible);
        Press(Assert.Single(VisibleCopies(group)));
        Assert.Equal(["First", "Second"], clipboard);

        foreach (var key in new[] { "test", "preview" })
        {
            var sample = Alert() with { Key = key };
            Assert.Null(Offer(sample));
            foreach (var style in Enum.GetValues<PopupStyle>())
                Assert.DoesNotContain(Buttons(PDPopup.MakeContent(PopupStyles.Single(sample, style, at, Offer(sample)))),
                    button => Name(button) is "Copy for Agent" or "Snooze");
            Assert.DoesNotContain(Buttons(PDPopupGroup.MakeContent("", [PopupStyles.Row(sample, at, true, copy: Offer(sample))])),
                button => Name(button) == "Copy for Agent");
        }
    });

    private static HwndSource Host(FrameworkElement view) => new(new HwndSourceParameters("popup-test")
    {
        Width = 420, Height = 480, WindowStyle = unchecked((int)0x80000000), PositionX = -32000, PositionY = -32000,
    }) { RootVisual = view };

    private static Alert Alert() =>
        new(Guid.NewGuid(), "Work", "session", "Work — Session", "85% used", AlertLevel.Warning, new(85, 80, null));

    private static IEnumerable<PDButton> VisibleCopies(DependencyObject root) =>
        Buttons(root).Where(b => b.IsVisible && Name(b) == "Copy for Agent");

    private static IEnumerable<PDButton> Buttons(DependencyObject root)
    {
        if (root is PDButton button) yield return button;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Buttons(child)) yield return nested;
    }

    private static string Name(PDButton button) => AutomationProperties.GetName(button);
    private static void Press(PDButton button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
}
