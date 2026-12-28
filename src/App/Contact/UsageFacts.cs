using System.Globalization;
using PadinaKit;

namespace AgentsMonitor.App;

internal static class UsageFacts
{
    public static SupportReceipt Receipt(AppStore store, int usageChecks, int alertsSent, DateTimeOffset? since)
    {
        var culture = CultureInfo.CurrentCulture;
        string Number(int value) => value.ToString("N0", culture);

        var headline = alertsSent > 0
            ? $"{Number(alertsSent)} alert{(alertsSent == 1 ? "" : "s")} sent"
            : $"{Number(usageChecks)} usage checks";
        if (since is { } date)
        {
            var pattern = culture.DateTimeFormat.ShortDatePattern;
            var yearFirst = pattern.IndexOf('y') < pattern.IndexOf('d') && pattern.IndexOf('y') < pattern.IndexOf('M');
            var monthFirst = pattern.IndexOf('M') < pattern.IndexOf('d');
            headline += " since " + date.ToLocalTime().ToString(yearFirst ? "yyyy MMM d" : monthFirst ? "MMM d, yyyy" : "d MMM yyyy", culture);
        }

        var lines = new List<(string Label, string Value)>();
        if (usageChecks > 0) lines.Add(("Usage checks", Number(usageChecks)));
        if (alertsSent > 0) lines.Add(("Alerts sent", Number(alertsSent)));
        if (store.Accounts.Count > 0) lines.Add(("Accounts watched", Number(store.Accounts.Count)));
        lines.Add(("Price paid", "$0.00"));
        return new($"{headline}.\nEvery limit watched for you. 🎯", lines,
            "Agents Monitor is free, open source and made by one person. Tip the human behind the meter? Supporters' feature requests go to the front of the queue.",
            "I only ask after a calm look at your usage — at most 3× a year.");
    }
}
