using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentPromptKit;
using PadinaKit;

namespace AgentsMonitor.App;

internal enum PopupEnd { User, Timer, Over, Quit, Locked, FullScreen, Quiet, NoDisplay, NoPlacement, Error }

/// <summary>Turns delivery observations into queued kit writes. No alert decision reads the history file.</summary>
internal sealed class MonitorNotices(string? path, TimeProvider clock, Action<Action>? onAppThread = null,
    AppStore? store = null)
{
    public const string DaysKey = "historyDays";
    public const string FileName = "notices.jsonl";

    private readonly TimeProvider time = clock;
    private readonly AppStore? source = store;
    private readonly Action<Action> receive = onAppThread ?? (action => action());
    private readonly HashSet<AlertNotice> open = [];
    private readonly Dictionary<Guid, AlertNotice> known = [];
    private readonly Dictionary<(Guid Account, string Key, AlertLevel Level), AlertNotice> latest = [];
    private Task? recovery;
    private bool ending;
    public NoticeHistory History { get; } = new(path, clock);

    public static int Days(JsonNode? value)
    {
        var number = Json.NumberOnly(value);
        return number is { } days && double.IsFinite(days) && days == Math.Truncate(days)
            ? (int)Math.Clamp(days, 1, 365) : 7;
    }

    public void Start(int days)
    {
        if (recovery is not null) return;
        var now = time.GetUtcNow();
        // Queue the snapshot ahead of the first new delivery. A copied prompt does not end a popup.
        var prior = History.Load();
        recovery = Task.Run(async () =>
        {
            var loaded = await prior;
            TrimFile(days, now);
            foreach (var entry in loaded.Entries.Where(WasOpen))
                History.Step(entry.Id, new(now, NoticeWhat.Interrupted, NoticeWho.App, "quit"));
        });
    }

    private static bool WasOpen(NoticeEntry entry)
    {
        if (entry.Kind is not ("limit" or "spend" or "balance")) return false;
        var last = entry.Steps.LastOrDefault(step => step.What is not (NoticeWhat.PhoneSent or NoticeWhat.PhoneFailed) &&
            step is not { What: NoticeWhat.Acted, Code: "copied" });
        return last is { What: NoticeWhat.ShownAgain or NoticeWhat.Snoozed } or { What: NoticeWhat.Shown, Code: not "banner" };
    }

    public static string? Words(NoticeStep step) => step.Code switch
    {
        "banner" => "Shown as a Windows notification",
        "over" => "It did not come back after the snooze",
        "windowsUnavailable" => "Windows did not accept the notification",
        "locked" => "The PC was locked",
        "fullScreen" => "A full-screen app was open",
        "windowsQuiet" => "Windows was holding pop-ups back",
        "noScreen" => "No display was on",
        "noPlacement" or "popupError" => "The pop-up could not stay open",
        _ => null,
    };

    public void Trim(int days)
    {
        var now = time.GetUtcNow();
        foreach (var notice in latest.Values.ToArray())
            if (!open.Contains(notice) && notice.LastEventAt < now.AddDays(-days)) Forget(notice);
        _ = Task.Run(() => TrimFile(days, now));
    }

    private void TrimFile(int days, DateTimeOffset now)
    {
        try { History.Trim(days, now); }
        catch (NoticeHistoryException) { }  // The history window reports read problems.
    }

    public AlertNotice Watch(Alert alert, NoticePrivacy privacy)
    {
        var notice = new AlertNotice(this, alert, privacy);
        if (latest.TryGetValue(notice.Subject, out var previous)) Forget(previous);
        latest[notice.Subject] = notice;
        return notice;
    }

    public void AccountChecked(Guid id)
    {
        if (ending || source is null) return;
        var now = time.GetUtcNow();
        foreach (var notice in latest.Values.Where(notice => notice.Subject.Account == id).ToArray())
            if (notice.LoginVersion != LoginVersion(id) ||
                source.CurrentAlert(notice.Original, notice.CopySubject?.At ?? notice.DeliveredAt, now) is null)
                Forget(notice);
    }

    private long LoginVersion(Guid account) => source?.AlertLoginVersion(account) ?? 0;

    private void Forget(AlertNotice notice)
    {
        known.Remove(notice.Id);
        if (latest.GetValueOrDefault(notice.Subject) == notice) latest.Remove(notice.Subject);
    }

    internal (Alert Alert, DateTimeOffset At)? Known(Guid id) =>
        !ending && known.TryGetValue(id, out var notice) && notice.LoginVersion == LoginVersion(notice.Subject.Account)
            ? notice.CopySubject : null;

    internal void Copied(Guid id)
    {
        if (known.TryGetValue(id, out var notice)) notice.Copied();
    }

    public async Task<bool> Flush(TimeSpan limit, PopupEnd? ending = null)
    {
        if (ending is { } reason && !this.ending)
        {
            this.ending = true;
            var now = time.GetUtcNow();
            foreach (var notice in open.ToArray()) notice.FinishAt(reason, now);
        }
        var pending = Task.Run(async () =>
        {
            if (recovery is { } start) await start;
            return History.Flush(limit);
        });
        try { return await pending.WaitAsync(limit); }
        catch (TimeoutException) { return false; }
    }

    internal sealed class AlertNotice : IAlertDeliveryNotice
    {
        private readonly MonitorNotices owner;
        private readonly NoticeEntry entry;
        private readonly NoticePrivacy initialPrivacy;
        private bool began, shown, snoozed, finished;
        private string? held;
        public Guid Id { get; } = Guid.NewGuid();
        internal (Guid Account, string Key, AlertLevel Level) Subject { get; }
        internal (Alert Alert, DateTimeOffset At)? CopySubject { get; private set; }
        internal DateTimeOffset LastEventAt { get; private set; }
        internal DateTimeOffset DeliveredAt { get; }
        internal long LoginVersion { get; }
        internal Alert Original { get; }

        internal AlertNotice(MonitorNotices owner, Alert alert, NoticePrivacy privacy)
        {
            this.owner = owner;
            Subject = (alert.AccountId, alert.Key, alert.Level);
            Original = alert;
            LoginVersion = owner.LoginVersion(alert.AccountId);
            LastEventAt = DeliveredAt = owner.time.GetUtcNow();
            initialPrivacy = privacy;
            entry = privacy.Entry(alert, Id);
        }

        public void Windows(bool accepted)
        {
            if (shown) return;
            Record(accepted ? NoticeWhat.Shown : NoticeWhat.NotShown, NoticeWho.App,
                accepted ? "banner" : held ?? "windowsUnavailable");
        }

        // Transport results arrive off the dispatcher. Begin and all later steps use the same dispatcher order as Clear.
        public void Phone(bool accepted) =>
            owner.receive(() => Record(accepted ? NoticeWhat.PhoneSent : NoticeWhat.PhoneFailed, NoticeWho.App));

        public void Show(Alert alert, DateTimeOffset? shownAt = null)
        {
            if (owner.ending || finished || (shown && !snoozed)) return;
            var at = owner.time.GetUtcNow();
            if (shown)
            {
                // A real return can appear after Clear. Present keeps the original lines if the entry still exists.
                var privacy = owner.source is { } store ? NoticePrivacy.Capture(store) : initialPrivacy;
                owner.History.Present(privacy.Entry(alert, Id), at: at);
                LastEventAt = at;
            }
            else Record(NoticeWhat.Shown, NoticeWho.App, at: at);
            shown = true;
            snoozed = false;
            owner.open.Add(this);
            CopySubject = (alert, shownAt ?? at);
            if (owner.latest.GetValueOrDefault(Subject) == this && LoginVersion == owner.LoginVersion(Subject.Account))
                owner.known[Id] = this;
        }

        public void Snooze(DateTimeOffset at, TimeSpan time)
        {
            if (!shown || finished) return;
            snoozed = true;
            Record(NoticeWhat.Snoozed, NoticeWho.You, at: at, until: at + time);
        }

        public void Copied()
        {
            if (shown) Record(NoticeWhat.Acted, NoticeWho.You, "copied");
        }

        public void Finish(PopupEnd reason)
        {
            // Let the application's bounded push drain finish before adding the final quit step.
            if (!shown || reason != PopupEnd.Quit) FinishAt(reason, owner.time.GetUtcNow());
        }

        internal void FinishAt(PopupEnd reason, DateTimeOffset at)
        {
            if (finished) return;
            var code = reason switch
            {
                PopupEnd.Over => "over",
                PopupEnd.Quit => "quit",
                PopupEnd.Locked => "locked",
                PopupEnd.FullScreen => "fullScreen",
                PopupEnd.Quiet => "windowsQuiet",
                PopupEnd.NoDisplay => "noScreen",
                PopupEnd.NoPlacement => "noPlacement",
                PopupEnd.Error => "popupError",
                _ => null,
            };
            if (!shown)
            {
                held = reason == PopupEnd.Quit ? null : code;
                return;
            }
            // The desktop can remove a waiting reminder from a group. Its retry still owns the snooze.
            if (snoozed && reason is not (PopupEnd.Over or PopupEnd.Quit)) return;
            finished = true;
            owner.open.Remove(this);
            if (reason == PopupEnd.Over) owner.Forget(this);
            var (what, who) = reason switch
            {
                PopupEnd.User => (NoticeWhat.Closed, NoticeWho.You),
                PopupEnd.Over => (NoticeWhat.Resolved, NoticeWho.App),
                PopupEnd.Quit => (NoticeWhat.Interrupted, NoticeWho.App),
                _ => (NoticeWhat.TimedOut, NoticeWho.App),
            };
            Record(what, who, code, at);
        }

        private void Record(string what, string who, string? code = null, DateTimeOffset? at = null, DateTimeOffset? until = null)
        {
            if (owner.ending && what != NoticeWhat.Interrupted) return;
            LastEventAt = at ?? owner.time.GetUtcNow();
            var step = new NoticeStep(LastEventAt, what, who, code, Until: until);
            if (began) owner.History.Step(Id, step);
            else
            {
                began = true;
                owner.History.Begin(entry with { Steps = [step] });
            }
        }
    }
}

/// <summary>Read only the two displayed lines. These snapshots let the worker remove known labels without reading live store state.</summary>
internal sealed record NoticePrivacy(Seq<OpenRouterKeyConfig> Keys, IEnumerable<string?> Hidden,
    IEnumerable<string?>? Topics = null)
{
    public static NoticePrivacy Capture(AppStore store)
    {
        var settings = store.Settings;
        var keys = store.OpenRouterKeys;
        var topics = new[] { settings.NtfyDefaultTopic, settings.OpenRouter.NtfyTopicOverride }
            .Concat(store.Accounts.Select(account => account.NtfyTopicOverride));
        var anthropic = store.AnthropicSpend switch
        {
            AnthropicSpendState.Ok ok => ok.Snapshot,
            AnthropicSpendState.Failed failed => failed.Last,
            _ => null,
        };
        return new(keys, keys.Select(key => key.LastLabel)
            .Concat(store.OpenRouterSnapshot?.Keys.Select(key => key.Label) ?? [])
            .Concat(anthropic?.Keys.Select(key => key.Hint) ?? []), topics);
    }

    public NoticeEntry Entry(Alert alert, Guid id)
    {
        var title = alert.Title;
        var kind = alert.Key is "spendBurst" or "spend|" ? "spend" : "limit";
        var topics = (Topics ?? []).OfType<string>().Where(value => value.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var hidden = Hidden.Concat(topics.Where(topic => topic.Length >= 8)).OfType<string>().Where(value => value.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(value => value.Length).ToArray();
        if (alert.AccountId == OpenRouter.AlertAccountId)
        {
            var target = alert.Key.Split('|', 3)[^1];
            kind = target == "balance" ? "balance" : "spend";
            if (Keys.FirstOrDefault(key => key.Id == target) is { } key && CopyForAgent.SafeKeyName(key) == "key")
                title = title.Replace($"OpenRouter — {key.DisplayName}", "OpenRouter — key", StringComparison.Ordinal);
        }
        return new() { Id = id, Kind = kind, Title = Safe(title), Place = Safe(alert.Body) };

        string Safe(string line)
        {
            foreach (var value in hidden)
                line = line.Replace(value, "[removed]", StringComparison.OrdinalIgnoreCase);
            // A topic called "work" can occur as part of another word in the displayed name.
            foreach (var topic in topics.Where(value => value.Length < 8))
                line = Regex.Replace(line, $@"(?<!\w){Regex.Escape(topic)}(?!\w)", "[removed]",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return Regex.Replace(AgentPromptText.WithoutSecrets(line), @"\b(?:(?:sk|rk|pk)[-_][\w.-]+|https?://\S+)",
                "[removed]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
