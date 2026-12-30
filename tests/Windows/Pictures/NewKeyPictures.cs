#if DEBUG
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using AgentsMonitor.App;
using PadinaDesign;

namespace AgentsMonitor.Tests;

public sealed class NewKeyPictures
{
    private static readonly NewKeyDefaults Hidden = new(Placement.Hidden, false);
    private static readonly KeyRef Research = new(KeyProvider.OpenRouter, "hash-research");
    private static readonly KeyRef Ci = new(KeyProvider.Anthropic, "apikey_3");

    [Fact]
    public Task Pictures() => WpfHost.Run(() =>
    {
        using var scene = NewKeys();
        var store = scene.Store;
        Assert.Equal(new[] { Research, Ci }, store.NewHiddenKeys().Select(key => key.Ref));
        WpfHost.Save("settings-new-keys", () => new PDSettings(SettingsWindow.Pages(store, scene.Shell), "API Keys"), 780, 760);

        var state = scene.State;
        state.OpenSections = [];
        state.OpenKeys = [];
        Panel("new-keys-collapsed");
        state.OpenSections = [PanelSection.Totals, PanelSection.OpenRouter, PanelSection.Anthropic];
        state.OpenKeys = ["total:main"];
        Panel("new-keys-expanded");

        void Panel(string name) =>
            WpfHost.Save(name, () => new PanelView(store, scene.Shell, state, capped: false), store.Settings.Look.PopoverWidth);
    });

    [Fact]
    public Task DefaultsAndNoticeActionsChangeTheStore() => WpfHost.Run(async () =>
    {
        using var scene = NewKeys();
        var store = scene.Store;
        var page = (FrameworkElement)ApiKeysPage.Build(store, scene.Shell);
        using var host = new HwndSource(new HwndSourceParameters("new-keys-test")
        {
            Width = 600, Height = 760, WindowStyle = unchecked((int)0x80000000), PositionX = -32000, PositionY = -32000
        }) { RootVisual = page };
        await WpfHost.Settle();

        T Named<T>(string name) where T : FrameworkElement =>
            LiveFocus.Descendants(page).OfType<T>().Single(control => AutomationProperties.GetName(control) == name);
        CheckBox Box(string name) => Named<CheckBox>("New keys: " + name);

        async Task Toggle(string name, bool on)
        {
            var box = Box(name);
            Assert.True(box.IsEnabled);
            Assert.True(box.Focusable);
            // As a screen reader does it: the box saves what the user toggles, not what code sets.
            if (box.IsChecked != on) ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();
            await WpfHost.Settle();
        }
        async Task Press(string name)
        {
            Named<PDButton>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WpfHost.Settle();
        }

        Assert.False(Box("Collapsed").IsEnabled);
        Assert.False(Box("Tray").IsEnabled);
        await Toggle("In Total", true);
        Assert.Equal(new NewKeyDefaults(Placement.Hidden, true), store.Settings.NewKeys);
        await Toggle("Show", true);
        Assert.Equal(Placement.More, store.Settings.NewKeys.Placement);
        await Toggle("Collapsed", true);
        Assert.Equal(Placement.Popover, store.Settings.NewKeys.Placement);
        await Toggle("Tray", true);
        Assert.Equal(Placement.MenuBar, store.Settings.NewKeys.Placement);
        Assert.All(store.NewHiddenKeys(), key => Assert.False(key.Counted));

        await Press("Show");
        Assert.Empty(store.NewHiddenKeys());
        Assert.All(store.KeyLines.Where(key => key.Ref == Research || key.Ref == Ci), key =>
        {
            Assert.Equal(Placement.More, key.Placement);
            Assert.True(key.Counted);
        });

        store.Settings = store.Settings with { NewKeys = Hidden };
        store.SetNewKeysForTesting([Research, Ci]);
        await WpfHost.Settle();
        await Press("Keep Hidden");
        Assert.Empty(store.NewHiddenKeys());
        Assert.All(store.KeyLines.Where(key => key.Ref == Research || key.Ref == Ci), key =>
        {
            Assert.Equal(Placement.Hidden, key.Placement);
            Assert.False(key.Counted);
        });
    });

    private static Scene NewKeys()
    {
        var scene = Scenes.Load("set-keys");
        var store = scene.Store;
        void Set(string property, object value) => typeof(AppStore).GetProperty(property)!.SetValue(store, value);

        Set(nameof(AppStore.Accounts), store.Accounts.Take(1).ToSeq());
        Set(nameof(AppStore.OpenRouterKeys), store.OpenRouterKeys.Where(key => key.Id != "hash-eval-batch").ToSeq());
        var snapshot = store.LastAnthropicSnapshot!;
        store.ApplyAnthropicSpend(snapshot with { Keys = snapshot.Keys.Where(key => key.Id != "apikey_4").ToSeq() });
        Set(nameof(AppStore.AnthropicKeyPrefs), ImmutableDictionary<string, KeyPrefs>.Empty);
        Seq<SpendGroup> groups =
        [
            new() { Name = "Developers", Members = [new(KeyProvider.Anthropic, "apikey_2"), new(KeyProvider.Anthropic, "apikey_prod"), Research] },
            new() { Name = "CI and bots", Members = [Ci, new(KeyProvider.OpenRouter, "hash-deleted")], ShowsWhenCollapsed = false }
        ];
        Set(nameof(AppStore.SpendGroups), groups);
        store.Settings = store.Settings with { NewKeys = Hidden };
        store.SetNewKeysForTesting([Research, Ci]);
        return scene;
    }
}
#endif
