using System.Reflection;
using System.Windows;
using AgentsMonitor.App;
using PadinaDesign;
using PadinaKit;

namespace AgentsMonitor.Tests;

/// <summary>The kit's cards, report form and usage switch with this app's words, as in a build that has the relay's address.</summary>
public sealed class ContactPictures
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly KitApp Built = new()
    {
        Name = "Agents Monitor", Slug = KitParts.Slug, Version = "1.26.0", DataFolder = "", Repo = new(KitParts.Repository),
        FeedbackEndpoint = new("https://example.invalid"),
    };

    [Fact]
    public Task Cards() => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        var receipt = Receipt(scene.Store);
        WpfHost.Save("support-card", () => Kit(typeof(ContactCards), "Support", Built, receipt, (Action<SupportAnswer>)(_ => { }), Scenes.Now), 390);
        WpfHost.Save("feedback-card", () => Kit(typeof(ContactCards), "Feedback", Built, (Action<FeedbackAnswer>)(_ => { }), 2), 390);
    });

    [Fact]
    public Task Report() => WpfHost.Run(() =>
    {
        using var scene = Scenes.Load("main");
        foreach (var kind in new[] { FeedbackKind.Bug, FeedbackKind.Feature })
            WpfHost.Save("form-" + kind.ToString().ToLowerInvariant(), () =>
            {
                var form = new ReportWindow(Built, 1, () => AgentsMonitor.UsageFacts.Diagnostics(scene.Store), supporterNote: KitParts.SupporterNote);
                typeof(ReportWindow).GetField("kind", Any)!.SetValue(form, kind);
                return (FrameworkElement)typeof(ReportWindow).GetMethod("Form", Any)!.Invoke(form, [null, false])!;
            }, 540);
    });

    [Fact]
    public Task UsageSwitch() => WpfHost.Run(() => WpfHost.Save("settings-usage-data", () =>
    {
        var usage = new UsageData(Built, new KitStore(null), 1, () => new(true, false, false), KitApps.UninstallKeys, appSettings: () => new Dictionary<string, string>());
        return new PDPane(UsageSettings.Group(usage, GeneralPage.Never)!);
    }, 560, 260));

    private static SupportReceipt Receipt(AppStore store) => global::AgentsMonitor.App.UsageFacts.Receipt(store, 2480, 14, Scenes.Now.AddDays(-24));

    private static FrameworkElement Kit(Type type, string method, params object[] arguments) =>
        (FrameworkElement)type.GetMethod(method, Any)!.Invoke(null, arguments)!;
}
