using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>What reports, the daily usage report and the two cards say about this copy.</summary>
internal static class UsageFacts
{
    /// <summary>The feature settings of `UsageData.usageSettings`, with the Mac's names and values.</summary>
    public static IReadOnlyDictionary<string, string> Settings(AppStore store, bool startsWithWindows) => new Dictionary<string, string>();

    /// <summary>Under "App and system details" of a report.</summary>
    public static IReadOnlyList<string> Diagnostics(AppStore store) => [];

    public static SupportReceipt Receipt(AppStore store, int usageChecks, int alertsSent, DateTimeOffset? since) => new("", [], "", "");
}
