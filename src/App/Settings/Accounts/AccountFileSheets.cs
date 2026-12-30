using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PadinaDesign;
using static PadinaDesign.PD;
using static AgentsMonitor.App.BasicSettings;

namespace AgentsMonitor.App;

internal sealed class AccountFileSheets(AppStore store, Shell shell)
{
    public const double Width = 530;
    private const string ExportTitle = "Export Accounts";
    private const string ImportTitle = "Import Accounts";
    private const string ImportedTitle = "Accounts Imported";
    private const string UndoTitle = "Undo Import";
    private const string Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
    private bool busy;

    public FrameworkElement Actions()
    {
        var buttons = new WrapPanel();
        Action? update = null;
        var export = new PDButton("Export…", () => Start(ExportTitle, Export), "Review what goes in the account file", small: true);
        var import = new PDButton("Import from File…", () => Start(ImportTitle, Import), "Choose an Agents Monitor account file", small: true);
        var undo = new PDButton("Undo Import…", () => Start(UndoTitle, ConfirmUndo), "Review and undo the last account import", small: true);
        foreach (var button in new[] { export, import, undo })
            buttons.Children.Add(button.Margin(0, 0, 8, 4));
        update = () =>
        {
            // Off as well as away: UI Automation still finds and presses a collapsed button that is on.
            (export.IsEnabled, import.IsEnabled, undo.IsEnabled) = (!busy, !busy, !busy && store.CanUndoAccountImport);
            undo.Visibility = store.CanUndoAccountImport ? Visibility.Visible : Visibility.Collapsed;
        };
        buttons.Loaded += (_, _) => { store.Changed -= update; store.Changed += update; update(); };
        buttons.Unloaded += (_, _) => store.Changed -= update;
        update();

        void Start(string title, Func<Window?, Task> action)
        {
            if (busy || shell.IsEnding) return;
            var window = Window.GetWindow(buttons);
            shell.WaitFor(Run());

            async Task Run()
            {
                busy = true;
                update?.Invoke();
                try { await action(window); }
                catch (AccountFileException error)
                {
                    if (!shell.IsEnding) await new Questions().Tell(title, error.Message);
                }
                finally { busy = false; update?.Invoke(); }
            }
        }

        return buttons;
    }

    private async Task Export(Window? owner)
    {
        var exported = await store.ExportAccountList();
        if (shell.IsEnding || owner is { IsVisible: false }) return;
        var accepted = false;
        AccountSheet.Open(shell, owner, ExportTitle, Width, close =>
            ExportSheet(exported, close, () => { accepted = true; close(); }));
        if (!accepted || shell.IsEnding) return;
        var dialog = new SaveFileDialog { Title = "Save Account File", FileName = AccountFile.Filename, Filter = Filter, DefaultExt = ".json" };
        if (!ShowDialog(dialog, owner)) return;
        var path = dialog.FileName;
        await Task.Run(() => exported.Write(path));
    }

    private async Task Import(Window? owner)
    {
        var dialog = new OpenFileDialog { Title = ImportTitle, Filter = Filter, CheckFileExists = true };
        if (!ShowDialog(dialog, owner)) return;
        var path = dialog.FileName;
        var file = await Task.Run(() => AccountFile.Read(path));
        var plan = await store.PlanAccountImport(file);
        if (shell.IsEnding || owner is { IsVisible: false }) return;
        AccountImportPlan? accepted = null;
        AccountSheet.Open(shell, owner, ImportTitle, Width, close =>
            ImportSheet(plan, close, preview => { accepted = preview; close(); }));
        if (accepted is null || shell.IsEnding) return;
        var result = await store.ApplyAccountImport(accepted);
        if (shell.IsEnding || owner is { IsVisible: false }) return;
        var undo = false;
        AccountSheet.Open(shell, owner, ImportedTitle, Width, close =>
            ResultSheet(result, close, () => { undo = true; close(); }, settingsImported: accepted.Changes.Count > 0));
        if (undo && !shell.IsEnding) await Undo(owner);
    }

    private static bool ShowDialog(FileDialog dialog, Window? owner) =>
        (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true;

    private async Task ConfirmUndo(Window? owner)
    {
        if (await new Questions().Ask("Undo Import?", AccountImportPlan.UndoQuestion, UndoTitle, danger: false)) await Undo(owner);
    }

    private async Task Undo(Window? owner)
    {
        var result = await store.UndoAccountImport();
        if (shell.IsEnding || owner is { IsVisible: false }) return;
        AccountSheet.Open(shell, owner, UndoTitle, Width, close =>
            AccountSheet.Build("Import Undone", "", Section("Undo changes",
                result.Sentences.Count == 0 ? ["There were no changes left to undo."] : result.Sentences), [Done(close)], scroll: true));
    }

    internal static PDSetupSheet ExportSheet(AccountFile.Exported exported, Action close, Action continueToSave)
    {
        var body = V(16, Section("In the file", exported.Included.Count == 0 ? ["No account names in this file."] : exported.Included,
            exported.Included.Count == 0 ? null : exported.NameNotice),
            Section("Not in the file", exported.NotInFile), Section("Left out", exported.LeftOut));
        return AccountSheet.Build(ExportTitle, "", body, [new PDButton("Cancel", close, "Close without exporting (Esc)").Cancel(),
            new PDButton("Save…", continueToSave, "Choose where to save the account file (Enter)", PDButtonKind.Filled).Default()], scroll: true);
    }

    internal static PDSetupSheet ImportSheet(AccountImportPlan plan, Action close, Action<AccountImportPlan> accept)
    {
        var preview = plan;
        var lists = new ContentControl { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var apply = new PDButton("Import", () => accept(preview), "Apply the changes shown here (Enter)", PDButtonKind.Filled).Default();
        void ShowPreview(bool takeSettings)
        {
            preview = plan.WithTakeSettings(takeSettings);
            lists.Content = V(16, Section("Adds", preview.Adds), Section("Changes", preview.Changes),
                Section("Left out", preview.LeftOut), Section("Stays", preview.Stays));
            apply.IsEnabled = preview.HasChanges;
        }

        ShowPreview(plan.TakeSettings);
        var toggle = new PDToggle("Take over the settings too", plan.TakeSettings, ShowPreview);
        return AccountSheet.Build(ImportTitle, "", V(16, toggle, lists), [new PDButton("Cancel", close, "Close without importing (Esc)").Cancel(), apply], scroll: true);
    }

    internal static PDSetupSheet ResultSheet(AccountImportResult result, Action close, Action undo, bool settingsImported = false)
    {
        var reverse = result.CanUndo ? new PDButton(UndoTitle, undo, "Reverse the last account import") : null;
        return AccountSheet.Build(ImportedTitle, "", V(16, Section("Added", result.Added), Section("Sign-in status", result.Sentences),
            result.Added.Count == 0 ? Said(settingsImported ? "The settings shown in the preview were imported." : "No accounts were added.",
                PDFont.Caption, PDColor.SecondaryInk, wrap: true) : null),
            [Done(close)], leading: reverse, scroll: true);
    }

    private static PDButton Done(Action close) => new PDButton("Done", close, "Close the result (Enter)", PDButtonKind.Filled).Default();

    private static FrameworkElement? Section(string heading, Seq<string> words, string? notice = null) => words.Count == 0
        ? null
        : V(6, Said(heading, PDFont.BodyStrong).Heading(2),
            notice is null ? null : Said(notice, PDFont.Small, PDColor.SecondaryInk, wrap: true), Lines(words));

    private static FrameworkElement Lines(IEnumerable<string> words) =>
        V(5, words.Select(word => Said(word, PDFont.Body, wrap: true)).ToArray());
}
