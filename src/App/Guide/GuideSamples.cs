using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentsMonitor.Platform;
using PadinaDesign;
using static PadinaDesign.PD;

namespace AgentsMonitor.App;

/// <summary>The real views, with made-up numbers and dates relative to each drawing.</summary>
internal static class GuideSamples
{
    internal const string FolderPrefix = "agents-monitor-guide-";

    internal static FrameworkElement TrayAndPanel() => Draw((shell, _) =>
    {
        var panel = new PanelView(shell.Store, shell, new PanelState(), capped: false);
        var tray = Tray(shell.Store, shell.Clock.GetUtcNow());
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(6, Frame(panel), tray);
    });

    internal static FrameworkElement Cards() => Draw((shell, _) =>
        Frame(AccountCards.Build(shell.Store, shell, new PanelState(), () => shell.Store.Accounts).Margin(10, 10, 10, 10)));

    internal static FrameworkElement Graphs() => Draw((shell, now) =>
    {
        var store = shell.Store;
        var account = store.Accounts[0];
        var numbers = store.States[account.Id].Numbers!;
        var history = Enumerable.Range(0, 49).Select(halfHours =>
        {
            var at = now.AddHours((halfHours - 48) / 2d);
            var session = 8 * ((halfHours + 2) % 10);
            var sample = new UsageSnapshot([
                new LimitInfo("session", session),
                new LimitInfo("weekly_all", 29 + halfHours / 4),
                new LimitInfo("weekly_scoped", 12 + halfHours / 4, model: "Fast")
            ], null, at);
            return UsageSample.From(account.Id, halfHours == 48 ? numbers : sample, at);
        }).ToSeq();
        Set(store, nameof(AppStore.History), ImmutableDictionary<Guid, Seq<UsageSample>>.Empty.Add(account.Id, history));

        var panel = new PanelState { Expanded = [account.Id] };
        return Frame(AccountCards.Build(store, shell, panel, () => [account]).Margin(10, 10, 10, 10));
    });

    internal static FrameworkElement Alerts()
    {
        var now = TimeProvider.System.GetUtcNow();
        var group = PDPopupGroup.MakeContent("", [
            PopupStyles.Row(Alert(critical: true, now), now, expanded: true),
            PopupStyles.Row(Alert(critical: false, now), now, expanded: false)
        ], count => PopupStyles.Count(count, AlertCase.Critical), PopupStyles.BlockWords);
        group.Width = PopupStyles.NoticeWidth;
        return Fit(group);
    }

    internal static FrameworkElement AlertStyles() => Draw((shell, now) =>
    {
        var meters = V(10,
            PDPopup.MakeContent(PopupStyles.Single(Alert(critical: false, now), PopupStyle.Meter, now)),
            PDPopup.MakeContent(PopupStyles.Single(Alert(critical: true, now), PopupStyle.Meter, now)));
        meters.Width = PopupStyles.NoticeWidth;
        var notices = new Viewbox { Width = 196, Child = meters, VerticalAlignment = VerticalAlignment.Center };
        var settings = Settings("Alert Style", AlertStylePage.Build(shell.Store, shell));
        return H(14, notices, settings);
    });

    internal static FrameworkElement Accounts() => Draw((shell, _) =>
    {
        var list = (PDPane)AccountsPage.Build(shell.Store, shell);
        // Keep the list and Show in large enough to read.
        list.MaxHeight = 300;
        return Settings("Accounts", list);
    });

    internal static FrameworkElement ApiSpend() => Draw((shell, now) =>
    {
        const string id = "my-agent";
        var store = shell.Store;
        Seq<OpenRouterKeyConfig> keys = [new() { Id = id, Source = KeySource.Managed, Nickname = id }];
        Set(store, nameof(AppStore.OpenRouterKeys), keys);
        Set(store, nameof(AppStore.OpenRouterState), new OpenRouterState.Ok(new(
            [new() { Id = id, Name = id, Label = id, UsageDaily = 3.20, UsageWeekly = 18.40, UsageMonthly = 61.10 }],
            new(100, 58), null, now)));
        Set(store, nameof(AppStore.AnthropicSpend), new AnthropicSpendState.Ok(new(
            [new("example-build", "Example Build", null, 42.50, 0, true, [], []),
             new("example-review", "Example Review", null, 18, 0, true, [], [])],
            now.AddDays(-1), null, now, [])));

        var panel = new PanelState { OpenSections = [PanelSection.OpenRouter] };
        return Frame(V(8, OpenRouterViews.Section(store, shell, panel), AnthropicSpendViews.Section(store, shell, panel)));
    });

    internal static FrameworkElement Menu() => Draw((shell, now) =>
    {
        // The menu's own entries. WPF shows a real menu only in a window of its own.
        var menu = Box(V(0, StatusTray.Menu(shell).Select(entry => entry is null
            ? new Border { Height = 1 }.Color(Border.BackgroundProperty, PDColor.Stroke).Margin(0, 4, 0, 4)
            : (UIElement)Fill(Said(entry.Title, PDFont.Body).Margin(12, 5, 24, 5), right: Text(entry.Key, PDFont.Body, PDColor.SecondaryInk).Margin(0, 5, 12, 5))).ToArray()),
            PDColor.Window, PDRadius.Group, 0, 4, PDColor.Stroke);
        menu.Width = 290;
        var tray = Tray(shell.Store, now);
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(2, menu, tray);
    });

    private static FrameworkElement Draw(Func<Shell, DateTimeOffset, FrameworkElement> draw)
    {
        var now = TimeProvider.System.GetUtcNow();
        // A fresh, uncreated home under temp. Never start the shell or store, even to load the sample numbers.
        var home = AppHome.Test(Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N")));
        var clock = new SampleClock(now);
        var log = new Log(home);
        using var backend = new Backend(home, Endpoints.Test(home, new("http://127.0.0.1:9/")), new NoSecrets(), new Questions(), clock, log);
        var shell = new Shell(backend, log, preview: true);
        using var kit = shell.Kit;
        FillAccounts(shell.Store, home, now);
        return Fit(draw(shell, now));
    }

    private static void FillAccounts(AppStore store, AppHome home, DateTimeOffset now)
    {
        Seq<Account> accounts =
        [
            new() { Name = "Claude", Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".claude")) },
            new() { Name = "Claude 2", Kind = new AccountKind.Remote() },
            new() { Name = "Codex", Provider = Provider.Codex, Kind = new AccountKind.Local(Path.Combine(home.UserHome, ".codex")) }
        ];
        Set(store, nameof(AppStore.Accounts), accounts);
        Set(store, nameof(AppStore.States), accounts.Zip(new (int Session, int Week, int? Fast)[] { (64, 41, 24), (93, 57, 22), (37, 31, null) })
            .ToImmutableDictionary(row => row.First.Id, row => State(row.Second)));
        Set(store, nameof(AppStore.LastRefresh), now);

        AccountState State((int Session, int Week, int? Fast) value)
        {
            var limits = new List<LimitInfo>
            {
                new("session", value.Session, resetsAt: now.AddMinutes(72)),
                new("weekly_all", value.Week, resetsAt: now.AddHours(59))
            };
            if (value.Fast is { } fast) limits.Add(new("weekly_scoped", fast, resetsAt: now.AddHours(90), model: "Fast"));
            return new AccountState.Ok(new(limits, null, now));
        }
    }

    private static Alert Alert(bool critical, DateTimeOffset now)
    {
        var name = critical ? "Claude 2" : "Claude";
        var key = critical ? "weekly_all" : "session";
        var percent = critical ? 96 : 82;
        return new(Guid.NewGuid(), name, key, name + (critical ? " — Week" : " — Session"),
            $"{percent}% used", critical ? AlertLevel.Critical : AlertLevel.Warning,
            new(percent, critical ? 95 : 80, now.AddSeconds(critical ? 213_000 : 4_350)));
    }

    private static FrameworkElement Tray(AppStore store, DateTimeOffset now)
    {
        var drawing = StatusTray.Drawing(StatusTray.Model(store, now), store.Settings.Look);
        var trayFill = new Border { Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(6) };
        var image = new Image { Width = 24, Height = 24 };
        trayFill.Child = image;
        Paint();
        BasicSettings.OnTheme(trayFill, Paint);
        return trayFill;

        void Paint()
        {
            var colours = StatusTray.Colours(PDLook.Dark ? TaskbarLook.Dark : TaskbarLook.Light, store.Settings.Look);
            trayFill.Background = new SolidColorBrush(BasicSettings.MediaColor(colours.Behind));
            image.Source = TrayIconRenderer.Picture(drawing, 24, colours);
        }
    }

    private static Border Frame(UIElement content) => new Border
    {
        Width = 500, CornerRadius = new CornerRadius(PDRadius.Card), BorderThickness = new Thickness(1),
        Child = content,
    }.Color(Border.BackgroundProperty, PDColor.Window).Color(Border.BorderBrushProperty, PDColor.Stroke);

    private static FrameworkElement Settings(string title, UIElement body) =>
        Frame(V(8, Text(title, PDFont.Headline).Margin(24, 12, 0, 0), body));

    private static FrameworkElement Fit(FrameworkElement content)
    {
        // GuideView has 510 × 248 inside the picture border. Leave room around the sample.
        var picture = new Viewbox
        {
            Child = content, MaxWidth = 484, MaxHeight = 226, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Focusable = false,
        };
        KeyboardNavigation.SetTabNavigation(picture, KeyboardNavigationMode.None);
        KeyboardNavigation.SetControlTabNavigation(picture, KeyboardNavigationMode.None);
        KeyboardNavigation.SetDirectionalNavigation(picture, KeyboardNavigationMode.None);
        picture.PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
        return picture;
    }

    // As in Scenes, the real store only exposes setters to its own code.
    private static void Set<T>(AppStore store, string property, T value) =>
        typeof(AppStore).GetProperty(property)!.SetValue(store, value);

    private sealed class SampleClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class NoSecrets : ISecretStore
    {
        public byte[] Read(string name) => throw new CredentialException(CredentialFault.NotFound);
        public void Write(string name, ReadOnlySpan<byte> secret) => throw new CredentialException(CredentialFault.BadPayload);
        public bool Delete(string name) => false;
    }
}
