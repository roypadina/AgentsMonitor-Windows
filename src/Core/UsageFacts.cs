using System.Globalization;

namespace AgentsMonitor;

/// <summary>The daily usage report's settings snapshot: fixed choices, flags and count ranges only.</summary>
public static class UsageFacts
{
    public static IReadOnlyDictionary<string, string> Settings(AppStore store, bool startsWithWindows)
    {
        var settings = store.Settings;
        var accounts = store.Accounts;
        var look = settings.Look;
        var defaults = new Look();
        var keys = store.OpenRouterKeys;
        var anthropicKeys = store.LastAnthropicSnapshot?.Keys ?? [];
        var phone = accounts.Any(a => a.NtfyEnabled &&
            (a.NtfyTopicOverride is { Length: > 0 } topic ? topic : settings.NtfyDefaultTopic).Length > 0);

        string Style(AlertCase alert)
        {
            var raw = settings.AlertStyles.GetValueOrDefault(Names.Of(alert), "default");
            return raw is "default" or "meter" or "hairline" or "capsule" or "island" ? raw : "other";
        }

        return new Dictionary<string, string>
        {
            ["cardOrder"] = Names.Of(look.Order),
            ["barStyle"] = Names.Of(look.BarStyle),
            ["barColor"] = Names.Of(look.BarColor),
            ["resetPlacement"] = Names.Of(look.ResetPlacement),
            ["resetFormat"] = Names.Of(look.ResetFormat),
            ["resetPrefix"] = Names.Of(look.ResetPrefix),
            ["captionColor"] = Names.Of(look.CaptionColor),
            ["chevron"] = Names.Of(look.Chevron),
            ["markStyle"] = Names.Of(look.MarkStyle),
            ["markColor"] = Names.Of(look.MarkColor),
            ["markSource"] = Names.Of(look.MarkSource),
            ["markBlocked"] = Names.Of(look.MarkBlocked),
            ["markFollowed"] = Names.Of(look.MarkFollowed),
            ["numberGlyph"] = Flag(look.NumberGlyph),
            ["markProviderGap"] = Flag(look.MarkProviderGap),
            ["providerStripe"] = Flag(look.ProviderStripe),
            ["providerLogo"] = Flag(look.ProviderLogo),
            ["dimBlocked"] = Flag(look.DimBlocked),
            ["barLabels"] = Flag(look.BarLabels),
            ["popoverGlyph"] = Flag(look.PopoverGlyph),
            ["expandOne"] = Flag(look.ExpandOne),
            ["detailEmail"] = Flag(look.DetailEmail),
            ["detailLimits"] = Flag(look.DetailLimits),
            ["detailResetDate"] = Flag(look.DetailResetDate),
            ["detailPace"] = Flag(look.DetailPace),
            ["detailSparklines"] = Flag(look.DetailSparklines),
            ["detailExtraUsage"] = Flag(look.DetailExtraUsage),

            ["popoverWidth"] = Changed(look.PopoverWidth, defaults.PopoverWidth),
            ["cardGap"] = Changed(look.CardGap, defaults.CardGap),
            ["cardPadding"] = Changed(look.CardPadding, defaults.CardPadding),
            ["cardRadius"] = Changed(look.CardRadius, defaults.CardRadius),
            ["nameWidth"] = Changed(look.NameWidth, defaults.NameWidth),
            ["barThickness"] = Changed(look.BarThickness, defaults.BarThickness),
            ["percentSize"] = Changed(look.PercentSize, defaults.PercentSize),
            ["captionSize"] = Changed(look.CaptionSize, defaults.CaptionSize),
            ["markSize"] = Changed(look.MarkSize, defaults.MarkSize),
            ["markGap"] = Changed(look.MarkGap, defaults.MarkGap),
            ["warnFrom"] = Changed(look.WarnFrom, defaults.WarnFrom),
            ["blockedAt"] = Changed(look.BlockedAt, defaults.BlockedAt),

            ["placeMenuBar"] = Bucket(accounts.Count(a => a.Placement == Placement.MenuBar)),
            ["placePopover"] = Bucket(accounts.Count(a => a.Placement == Placement.Popover)),
            ["placeMore"] = Bucket(accounts.Count(a => a.Placement == Placement.More)),
            ["placeHidden"] = Bucket(accounts.Count(a => a.Placement == Placement.Hidden)),
            ["macAlertsOff"] = Bucket(accounts.Count(a => !a.DesktopAlerts)),
            ["phoneAlertsOn"] = Bucket(accounts.Count(a => a.NtfyEnabled)),
            ["orBalance"] = settings.OpenRouter.BalancePlacement.Stored(),
            ["orDesktopAlerts"] = Flag(settings.OpenRouter.DesktopAlerts),
            ["orPhoneAlerts"] = Flag(settings.OpenRouter.NtfyEnabled),
            ["orKeysInMenu"] = Bucket(keys.Count(k => k.Placement == Placement.MenuBar)),
            ["orKeysInPopover"] = Bucket(keys.Count(k => k.Placement == Placement.Popover)),
            ["spendRules"] = Bucket(store.SpendRules.Count),
            ["spendRulesOn"] = Bucket(store.SpendRules.Count(r => r.Enabled)),
            ["anthropicPins"] = Bucket(store.AnthropicKeyPrefs.Values.Count(p => p.Placement.ShowsInPopover())),
            ["orKeysHidden"] = Bucket(keys.Count(k => k.Placement == Placement.Hidden)),
            ["orKeysUncounted"] = Bucket(keys.Count(k => !k.Counted)),
            ["anthropicKeysHidden"] = Bucket(anthropicKeys.Count(k => store.AnthropicPrefs(k.Id).Placement == Placement.Hidden)),
            ["anthropicKeysUncounted"] = Bucket(anthropicKeys.Count(k => !store.AnthropicPrefs(k.Id).Counted)),
            ["customTotals"] = Bucket(store.SpendGroups.Count),
            ["customTotalsPinned"] = Bucket(store.SpendGroups.Count(g => g.ShowsWhenCollapsed)),
            ["customTotalsMixed"] = Flag(store.SpendGroups.Any(g => g.Members.Select(m => m.Provider).Distinct().Count() > 1)),
            ["anthropicPeriod"] = Names.Of(store.AnthropicPeriod),

            ["claudeAccounts"] = Bucket(accounts.Count(a => a.Provider == Provider.Claude)),
            ["codexAccounts"] = Bucket(accounts.Count(a => a.Provider == Provider.Codex)),
            ["geminiAccounts"] = Bucket(accounts.Count(a => a.Provider == Provider.Gemini)),
            ["remoteAccounts"] = Bucket(accounts.Count(a => a.Kind is AccountKind.Remote)),
            ["pollSeconds"] = settings.PollSeconds.ToString(CultureInfo.InvariantCulture),
            ["alertsOn"] = Flag(settings.AlertsEnabled),
            ["warningAlerts"] = Flag(settings.WarningAlerts),
            ["criticalAlerts"] = Flag(settings.CriticalAlerts),
            ["extraUsageAlerts"] = Flag(settings.ExtraUsageAlerts),
            ["defaultThresholds"] = Flag(settings.Thresholds == new AlertThresholds()),
            ["toast"] = Flag(settings.ToastEnabled),
            ["sound"] = Flag(settings.SoundEnabled),
            ["macAlerts"] = Flag(accounts.Any(a => a.DesktopAlerts)),
            ["phoneAlerts"] = Flag(phone),
            ["phoneSelfHosted"] = Flag(phone && settings.NtfyServer != "https://ntfy.sh"),
            ["styleWarning"] = Style(AlertCase.Warning),
            ["styleCritical"] = Style(AlertCase.Critical),
            ["groupAlwaysExpanded"] = Flag(settings.GroupAlwaysExpanded),
            ["numberFollows"] = look.NumberFollows is NumberFollow.MostRoom or NumberFollow.Worst or NumberFollow.Local
                ? look.NumberFollows : "account",
            ["numberSource"] = Names.Of(look.NumberSource),
            ["numberVisible"] = Names.Of(look.NumberVisible),
            ["marks"] = Names.Of(look.MarkScope),
            ["menuBarSpend"] = Flag(settings.MenuBarShowSpend),
            ["defaultLook"] = Flag(look == defaults),
            ["providerBadge"] = Names.Of(settings.ProviderBadge),
            ["providerColors"] = Flag(settings.ProviderColors),
            ["openRouterKeys"] = Bucket(keys.Count),
            ["openRouterManagement"] = Flag(settings.OpenRouter.ManagementKeyConfigured),
            ["anthropicApi"] = Flag(store.AnthropicSpend is not AnthropicSpendState.Off),
            ["launchAtLogin"] = Flag(startsWithWindows),
        };
    }

    public static IReadOnlyList<string> Diagnostics(AppStore store)
    {
        var accounts = store.Accounts;
        return
        [
            FormattableString.Invariant($"Accounts: {accounts.Count(a => a.Provider == Provider.Claude)} Claude, {accounts.Count(a => a.Provider == Provider.Codex)} OpenAI, {accounts.Count(a => a.Provider == Provider.Gemini)} Gemini"),
            $"Alerts: {(store.Settings.AlertsEnabled ? "on" : "off")}",
        ];
    }

    private static string Flag(bool value) => value ? "true" : "false";
    private static string Changed(int value, int defaultValue) => value == defaultValue ? "default" : "custom";
    private static string Bucket(int count) => count switch
    {
        0 => "0",
        <= 2 => "1-2",
        <= 5 => "3-5",
        <= 10 => "6-10",
        _ => "11+",
    };
}
