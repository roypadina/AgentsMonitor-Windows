namespace AgentsMonitor.App;

internal sealed class PopupQueue(TimeProvider clock)
{
    internal sealed class Entry(Alert alert, PopupStyle style, bool sound = false, Action<bool>? completed = null,
        MonitorNotices.AlertNotice? notice = null)
    {
        private (Alert Original, DateTimeOffset SnoozedAt)? reminder;
        public Guid Id { get; } = notice?.Id ?? Guid.NewGuid();
        public MonitorNotices.AlertNotice? Notice => notice;
        public Alert Alert { get; private set; } = alert;
        public PopupStyle Style { get; private set; } = style;
        public bool Sound { get; private set; } = sound;
        public bool IsReminder => reminder is not null;
        public DateTimeOffset? ShownAt { get; set; }
        public DateTimeOffset Deadline { get; set; }

        public void Complete(bool shown)
        {
            var notify = completed;
            completed = null;
            if (shown)
            {
                if (notify is not null) notice?.Show(Alert, ShownAt);
                reminder = null;
            }
            notify?.Invoke(shown);
        }

        public void BeginReminder(DateTimeOffset snoozedAt)
        {
            reminder = (Alert, snoozedAt);
            Sound = false;
            ShownAt = null;  // Copy for Agent describes the numbers at this showing.
        }

        public void AwaitPresentation(Action retry) => completed = shown => { if (!shown) retry(); };

        public bool RefreshReminder(Func<Alert, DateTimeOffset, Alert?> current, Func<Alert, PopupStyle> style)
        {
            if (reminder is not { } saved) return true;
            if (current(saved.Original, saved.SnoozedAt) is not { } fresh)
            {
                reminder = null;
                completed = null;
                notice?.Finish(PopupEnd.Over);
                return false;
            }
            Alert = fresh;
            Style = style(fresh);
            return true;
        }
    }

    internal sealed record Shown(Entry? Single)
    {
        public static readonly Shown Block = new(Single: null);
    }

    private readonly List<Entry> pending = [];
    private readonly List<Entry> items = [];
    private readonly List<Entry[]> sounds = [];

    public IReadOnlyList<Entry> Items => items;
    public Entry? Previewed { get; private set; }

    public void Enqueue(Entry entry) => pending.Add(entry);

    public bool Flush()
    {
        if (pending.Count == 0) return false;
        var now = clock.GetUtcNow();
        foreach (var item in pending) item.Deadline = now.AddSeconds(Duration(item.Alert));
        items.AddRange(pending);
        var sounded = pending.Where(item => item.Sound).ToArray();
        if (sounded.Length > 0) sounds.Add(sounded);
        pending.Clear();
        Previewed = null;
        return true;
    }

    public void Preview(Entry entry)
    {
        entry.Deadline = clock.GetUtcNow().AddSeconds(Duration(entry.Alert));
        Previewed = entry;
    }

    public Shown? Target(Shown? current, bool held, Func<Entry, bool>? prepare = null)
    {
        if (Previewed is { } sample) return new(sample);
        var target = Target(items, current, held);
        if (prepare is null) return target;
        while (target?.Single is { } single && !prepare(single))
        {
            items.Remove(single);
            target = Target(items, current, held);
        }
        if (target == Shown.Block && items.RemoveAll(item => !prepare(item)) != 0)
            return Target(items, current, held);
        return target;
    }

    internal static Shown? Target(IReadOnlyList<Entry> entries, Shown? current, bool held)
    {
        if (entries.Count == 0) return null;
        if (held && current is not null && (current.Single is null || entries.Contains(current.Single))) return current;
        return entries.Count == 1 ? new Shown(entries[0]) : Shown.Block;
    }

    public static int Duration(Alert alert) => alert.Case == AlertCase.Critical ? 8 : 4;

    public int Seconds(Shown target)
    {
        var deadline = target.Single?.Deadline ?? items.Max(item => item.Deadline);
        return Math.Max(1, (int)Math.Ceiling((deadline - clock.GetUtcNow()).TotalSeconds));
    }

    // The window owns its timer. Keep deadlines for the alerts that will move to a new window.
    public void Released(Shown? showing)
    {
        var grace = clock.GetUtcNow().AddSeconds(2);
        foreach (var item in items)
            if (showing?.Single == item || item.Deadline < grace) item.Deadline = grace;
    }

    public AlertCase[] TakeSounds(Shown showing)
    {
        List<AlertCase> result = [];
        for (var i = 0; i < sounds.Count;)
        {
            // A reminder can rejoin with the original entry still referenced by an unplayed batch.
            var batch = sounds[i].Where(item => item.Sound && items.Contains(item)).ToArray();
            if (batch.Length > 0 && showing.Single is { } single && !batch.Contains(single))
            {
                i++;
                continue;
            }
            sounds.RemoveAt(i);
            if (batch.Length > 0)
                result.Add(batch.Any(item => item.Alert.Case == AlertCase.Critical) ? AlertCase.Critical : AlertCase.Warning);
        }
        return [.. result];
    }

    public void Dismiss(Entry entry, PopupEnd? reason = null)
    {
        if (items.Remove(entry))
        {
            if (reason is { } end) entry.Notice?.Finish(end);
            entry.Complete(shown: false);
        }
        if (Previewed == entry) Previewed = null;
    }

    public bool Snooze(Entry entry)
    {
        if (!items.Remove(entry)) return false;
        // It was answered here. Its first delivery may go silently into Windows' notification centre.
        entry.Complete(shown: true);
        return true;
    }

    public void DismissBlock(PopupEnd? reason = null)
    {
        foreach (var item in items)
        {
            if (reason is { } end) item.Notice?.Finish(end);
            item.Complete(shown: false);
        }
        items.Clear();
        sounds.Clear();
    }

    public void Clear(PopupEnd? reason = null)
    {
        DismissBlock(reason);
        foreach (var item in pending)
        {
            if (reason is { } end) item.Notice?.Finish(end);
            item.Complete(shown: false);
        }
        pending.Clear();
        Previewed = null;
    }
}
