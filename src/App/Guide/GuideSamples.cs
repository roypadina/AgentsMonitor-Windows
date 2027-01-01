using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AgentsMonitor.Platform;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace AgentsMonitor.App;

/// <summary>The real views, with made-up numbers and dates relative to each drawing.</summary>
internal static class GuideSamples
{
    internal const string FolderPrefix = "agents-monitor-guide-";

    internal static FrameworkElement TrayAndPanel() => Draw((shell, _) =>
    {
        var panel = new PanelView(shell.Store, shell, new PanelState(), capped: false) { Width = double.NaN };
        var frame = Frame(panel);
        frame.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.36 };
        var tray = Tray(shell.Store, shell.Clock.GetUtcNow());
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(6, frame, tray);
    });

    internal static FrameworkElement Cards() => Draw((shell, _) =>
        Frame(AccountCards.Build(shell.Store, shell, new PanelState(), () => shell.Store.Accounts).Margin(10, 10, 10, 10)));

    internal static FrameworkElement Graphs() => Draw((shell, now) =>
    {
        var store = shell.Store;
        var account = store.Accounts[0];
        var numbers = store.States[account.Id].Numbers!;
        store.Settings = store.Settings with
        {
            Look = store.Settings.Look with
            {
                Chevron = ChevronMode.Always, ResetPlacement = ResetPlacement.Hidden,
                DetailLimits = false, DetailExtraUsage = false
            }
        };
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
        var card = AccountCards.Build(store, shell, panel, () => [account]);
        card.Width = 460;
        return card;
    });

    internal static FrameworkElement Alerts()
    {
        var now = TimeProvider.System.GetUtcNow();
        var group = PDPopupGroup.MakeContent("", [
            PopupStyles.Row(Alert(critical: true, now), now, expanded: true, copy: () => { }, snooze: SampleSnooze()),
            PopupStyles.Row(Alert(critical: false, now), now, expanded: false, copy: () => { }, snooze: SampleSnooze())
        ], count => PopupStyles.Count(count, AlertCase.Critical), PopupStyles.BlockWords);
        group.Width = PopupStyles.NoticeWidth;
        return Fit(group);
    }

    internal static FrameworkElement CopyForAgent()
    {
        var now = TimeProvider.System.GetUtcNow();
        var toast = PDPopup.MakeContent(PopupStyles.Single(Alert(critical: false, now), PopupStyle.Meter, now, () => { }, SampleSnooze()));
        toast.Width = PopupStyles.NoticeWidth;
        return Fit(toast);
    }

    internal static FrameworkElement NotificationHistory()
    {
        var (page, _) = HistorySample();
        (page.Width, page.Height) = (510, 560);
        return Fit(page);
    }

    internal static (NoticeHistoryPage Page, NoticeFeed Feed) HistorySample(bool empty = false)
    {
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        var history = new NoticeHistory(null);
        var missed = Guid.NewGuid();
        if (!empty)
        {
            Add(Guid.NewGuid(), "spend", "OpenRouter — all keys", "$14.20 spent today · over $12.00", 8,
                NoticeWhat.Snoozed, NoticeWho.You, until: now.AddHours(1));
            Add(missed, "limit", "Claude — Session", "82% used", 15, NoticeWhat.TimedOut, NoticeWho.App);
            Add(Guid.NewGuid(), "limit", "Codex — Week", "95% used", 23, NoticeWhat.Acted, NoticeWho.You, "copied");
            Add(Guid.NewGuid(), "balance", "OpenRouter — balance", "$8.70 left · below $10.00", 34,
                NoticeWhat.PhoneSent, NoticeWho.App, banner: true);
        }
        var feed = new NoticeFeed(history);
        if (!empty) feed.OpenId = missed;
        var page = AgentsMonitor.App.NotificationHistory.Page(feed, () => 7, entry => entry.Id == missed
            ? new([new("copy", PopupCopy.Label, () => { }, PDGlyph.Copy, PopupCopy.Tip, Prominent: true)]) : new());
        return (page, feed);

        void Add(Guid id, string kind, string title, string place, int minutesAgo, string what, string who,
            string? code = null, DateTimeOffset? until = null, bool banner = false)
        {
            var at = now.AddMinutes(-minutesAgo);
            history.Begin(new()
            {
                Id = id, Kind = kind, Title = title, Place = place,
                Steps = [new(at, NoticeWhat.Shown, NoticeWho.App, banner ? "banner" : null),
                         new(at.AddSeconds(8), what, who, code, Until: until)]
            });
        }
    }

    internal static PDButton SampleSnooze() => PopupStyles.SnoozeButton(_ => { }, (_, _) => { });

    internal static FrameworkElement UpdateNotices()
    {
        var app = new KitApp
        {
            Name = "Agents Monitor", Slug = KitParts.Slug, Version = "1.0", DataFolder = "",
            Repo = new(KitParts.Repository), UpdateFeed = new("https://example.invalid/appcast.xml"),
            UpdateKey = "sample",
        };
        var store = new KitStore(null);
        store.Set("updates.offeredVersion", "1.1.0.0");
        store.Set("updates.offeredVersionText", "1.1.0");
        using var updater = new Updater(app, store, new(() => null, _ => Task.CompletedTask, () => { }, run => run(), () => TimeSpan.Zero));
        updater.CheckAutomatically = true;
        updater.PopUp = UpdatePopUp.Weekly;
        return Fit(Settings("General", new PDPane(UpdateSettings.Group(updater))));
    }

    internal static FrameworkElement AlertStyles() => Draw((shell, now) =>
    {
        var meters = V(8, Meter("Warning alerts · Meter", critical: false), Meter("Critical alerts · Meter", critical: true));
        var settings = new Viewbox
        {
            Width = 224, Child = Settings("Alert Style", AlertStylePage.Build(shell.Store, shell)),
            VerticalAlignment = VerticalAlignment.Center
        };
        return H(12, meters, settings);

        FrameworkElement Meter(string caption, bool critical)
        {
            var toast = PDPopup.MakeContent(PopupStyles.Single(Alert(critical, now), PopupStyle.Meter, now));
            toast.Width = PopupStyles.NoticeWidth;
            return V(4, Text(caption, PDFont.SmallStrong, PDColor.SecondaryInk), new Viewbox { Width = 248, Child = toast });
        }
    });

    internal static FrameworkElement Accounts() => Draw((shell, _) =>
    {
        var store = shell.Store;
        var page = (PDPane)AccountsPage.Build(store, shell);
        // Use the page's list and buttons with just the three settings shown in the guide.
        var stack = (PDStack)page.Content;
        var list = (PDGroup)stack.Children[0];
        stack.Children.Remove(list);
        var account = store.Accounts[0];
        var options = new PDGroup("",
            new PDPicker<Placement>("Show in", Enum.GetValues<Placement>().Select(p => (p, p.Label())), account.Placement, _ => { }),
            new PDToggle("Windows alerts", account.DesktopAlerts, _ => { }),
            new PDToggle("ntfy alerts", account.NtfyEnabled, _ => { }));
        return Frame(V(6, list, options).Margin(8, 8, 8, 8));
    });

    internal static FrameworkElement AccountFilePreview() => Draw((shell, _) =>
    {
        var home = shell.Backend.Home.UserHome;
        var stays = shell.Store.Accounts[0];
        var added = new Account { Name = "Studio", Kind = new AccountKind.Local(Path.Combine(home, ".claude-studio")) };
        var facts = new Dictionary<string, AccountFile.FolderFact>
        {
            [".claude"] = AccountFile.FolderFact.Folder,
            [".claude-studio"] = AccountFile.FolderFact.Folder,
        };
        var file = AccountFile.Read(AccountFile.Export([stays, added], new Settings(), home, facts).Bytes);
        return Frame(AccountFileSheets.ImportSheet(new(file, [stays], new(), home, facts), () => { }, _ => { }));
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
        var sections = V(10, OpenRouterViews.Section(store, shell, panel), AnthropicSpendViews.Section(store, shell, panel));
        sections.Width = 460;
        return sections;
    });

    internal static FrameworkElement Menu() => Draw((shell, now) =>
    {
        // The menu's own entries. WPF shows a real menu only in a window of its own.
        var menu = Box(V(0, StatusTray.Menu(shell).Select(MenuRow).ToArray()),
            PDColor.Window, PDRadius.Group, 0, 4, PDColor.Stroke);
        menu.Width = 290;
        var tray = Tray(shell.Store, now);
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(2, menu, tray);

        static UIElement MenuRow(PDMenuEntry? entry)
        {
            if (entry is null)
                return new Border { Height = 1 }.Color(Border.BackgroundProperty, PDColor.Stroke).Margin(0, 4, 0, 4);
            var selected = entry.Title == "Agents Monitor Guide";
            var name = Said(entry.Title, selected ? PDFont.BodyStrong : PDFont.Body,
                selected ? PDColor.OnAccent : PDColor.Ink).Margin(selected ? 6 : 12, 5, 24, 5);
            if (selected)
                return Box(name, PDColor.Accent, PDRadius.Field).Margin(6, 0, 6);
            return Fill(name, right: Text(entry.Key, PDFont.Body, PDColor.SecondaryInk).Margin(0, 5, 12, 5));
        }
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
