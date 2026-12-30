using System.Text.Json.Nodes;
using static AgentsMonitor.CommandValue;
using static AgentsMonitor.CommandState;
using static AgentsMonitor.CommandSettings;

namespace AgentsMonitor;

internal sealed partial class CommandEdit
{
    public void Import(AccountImportPlan plan)
    {
        foreach (var (entry, name) in plan.Additions)
        {
            const string key = "accounts.add";
            Record(key, null, Obj(("name", name), ("provider", ProviderName(entry.Provider.Stored())),
                ("folder", entry.Folder is { } folder ? "~/" + folder : null), ("showIn", ShowIn(entry.Placement.Stored())),
                ("desktopAlerts", entry.DesktopAlerts)));
            if (!entry.DesktopAlerts) Record(key + ".desktopAlerts", true, false, Protection.Off);
            if (entry.OwnLogin) notes.Add($"Use Sign In Again in the app for {name}.");
        }
        foreach (var edit in plan.AccountChanges)
        {
            string key = "accounts." + edit.Id;
            if (edit.Name is { } name && State.Profiles.FirstOrDefault(a => Id(a) == edit.Id) is { } old)
                Record(key + ".name", PrivateAccount(old), name.New);
            if (edit.Placement is { } placement)
                Record(key + ".showIn", ShowIn(placement.Old.Stored()), ShowIn(placement.New.Stored()));
            if (edit.DesktopAlerts is { } desktop) Record(key + ".desktopAlerts", desktop.Old, desktop.New, Protection.Off);
        }
        var next = plan.OriginalSettings;
        foreach (var field in AccountFileSetting.Fields)
            if (plan.SettingChanges.FirstOrDefault(change => change.Key == field.Key) is { } change)
                next = field.Set(next, change.New);
        foreach (var entry in Entries)
            if (entry.Read is { } read) Record(entry.Key, read(plan.OriginalSettings), read(next), entry.Guard);
        notes.AddRange(plan.LeftOut);
        if (plan.Stays.Count > 0) notes.Add($"{plan.Stays.Count} matching accounts stay as they are.");
        if (plan.HasChanges) notes.Add("Undo Import is available in Settings › Accounts after applying.");
    }
}
