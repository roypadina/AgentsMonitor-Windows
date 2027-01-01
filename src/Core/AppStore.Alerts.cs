namespace AgentsMonitor;

public sealed partial class AppStore
{
    /// <summary>Reads the latest numbers for a reminder without changing alert memory or announcing a new alert.</summary>
    public Alert? CurrentAlert(Alert original, DateTimeOffset snoozedAt, DateTimeOffset? now = null)
    {
        if (!Settings.ToastEnabled || !Settings.Allows(original)) return null;
        var at = now ?? clock.GetUtcNow();
        if (original.AccountId == OpenRouter.AlertAccountId) return CurrentSpendRule(original, snoozedAt, at);

        var account = Accounts.FirstOrDefault(account => account.Id == original.AccountId);
        if (account is not { DesktopAlerts: true } || States.GetValueOrDefault(account.Id) is not AccountState.Ok { Snapshot: var snapshot })
            return null;
        return original.Key == "spendBurst"
            ? (Settings.ExtraUsageAlerts ? alertEngine.CurrentSpendBurst(original, account, snapshot.Spend, at) : null)
            : alertEngine.CurrentLimitAlert(original, account, snapshot, at);
    }

    private Alert? CurrentSpendRule(Alert original, DateTimeOffset snoozedAt, DateTimeOffset now)
    {
        if (!Settings.OpenRouter.DesktopAlerts || OpenRouterState is not OpenRouterState.Ok { Snapshot: var snapshot })
            return null;
        var parts = original.Key.Split('|', 3);
        if (parts.Length != 3 || parts[0] != "or" || !Guid.TryParse(parts[1], out var ruleId) ||
            SpendRules.FirstOrDefault(rule => rule.Id == ruleId) is not { } rule) return null;
        if (original.SpendRule is not { } issued || (issued with { Threshold = rule.Threshold }) != rule) return null;
        if (rule.Kind == SpendRuleKind.Balance && !Settings.OpenRouter.ManagementKeyConfigured) return null;
        var configured = OpenRouterKeys.Select(key => key.Id).ToHashSet(StringComparer.Ordinal);
        snapshot = snapshot with { Keys = snapshot.Keys.Where(key => configured.Contains(key.Id)).ToSeq() };
        var key = snapshot.Keys.FirstOrDefault(key => key.Id == parts[2]);
        if (rule.WindowStart(key, snoozedAt) != rule.WindowStart(key, now)) return null;

        // Evaluate only the matching rule, with throwaway memory so the next live poll still dedupes normally.
        return new AlertEngine().EvaluateSpendRules([rule], snapshot,
            id => OpenRouterKeys.FirstOrDefault(key => key.Id == id)?.DisplayName ?? "OpenRouter key",
            (id, window) => RollingSpent(id, window, now), now)
            .FirstOrDefault(alert => alert.Key == original.Key && alert.Level == original.Level);
    }
}
