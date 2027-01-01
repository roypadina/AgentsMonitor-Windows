namespace AgentsMonitor;

/// <summary>
/// Every request the store makes. `UsageServices` is the real one; tests give their own. Failures: <see cref="UsageException"/>. Nothing here decides
/// when to ask, keeps numbers or shows words.
/// </summary>
public interface IUsageServices
{
    /// <param name="sharedFolder">The profile folder of another program's sign-in: the answer goes through the shared usage cache. null: always from the server.</param>
    Task<UsageSnapshot> Claude(Credential credential, string? sharedFolder, CancellationToken stop);
    Task<UsageSnapshot> OpenAI(Credential credential, CancellationToken stop);
    /// <summary>Google's tool, at its own calm pace (10 minutes after an answer, 2 after a failure) and never twice at once. <paramref name="fresh"/> skips the wait.</summary>
    Task<GeminiResult> Gemini(bool fresh, CancellationToken stop);

    /// <summary>All pages (at most 10 of 100).</summary>
    Task<Seq<OpenRouterKeyUsage>> OpenRouterKeys(string managementKey, CancellationToken stop);
    Task<OpenRouterBalance> OpenRouterCredits(string managementKey, CancellationToken stop);
    Task<OpenRouterKeyUsage> OpenRouterKey(string apiKey, string id, CancellationToken stop);
    Task<OpenRouterKeyActivity> OpenRouterActivity(string managementKey, string keyHash, CancellationToken stop);

    Task<AnthropicSpendSnapshot> AnthropicSpend(string adminKey, CancellationToken stop);
}

/// <summary>The channels an alert goes out on. The app draws the pop-up and Windows' notification; ntfy is `AlertDelivery`'s own.</summary>
public interface IAlertChannels
{
    /// <summary>The app's own pop-up, with Windows' sound for its level when <paramref name="sound"/>.
    /// Call <paramref name="completed"/> with whether it was shown. On shutdown the app can drop queued alerts.</summary>
    void PopUp(Alert alert, bool sound, Action<bool> completed);
    /// <summary>Windows' notification centre; <paramref name="banner"/> lets Windows show it on the screen too.</summary>
    void Notify(Alert alert, bool banner);

    void PopUp(Alert alert, bool sound, Action<bool> completed, IAlertDeliveryNotice? notice) => PopUp(alert, sound, completed);
    bool Notify(Alert alert, bool banner, IAlertDeliveryNotice? notice)
    {
        Notify(alert, banner);
        return false;
    }
}

/// <summary>An optional observer of a single alert's channel results.</summary>
public interface IAlertDeliveryNotice
{
    Guid Id { get; }
    void Windows(bool accepted);
    void Phone(bool accepted);
}
