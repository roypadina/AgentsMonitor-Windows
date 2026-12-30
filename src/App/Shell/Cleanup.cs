using System.IO;
using System.Security;
using AgentsMonitor.Platform;

namespace AgentsMonitor.App;

/// <summary>`--cleanup`, for the uninstaller: undoes what the app set up outside its own folders. Accounts and settings are the user's and stay.</summary>
internal static class Cleanup
{
    /// <summary>The setup shows its lines to the user when the clean-up failed, and deletes an old one first.</summary>
    internal const string Problem = "uninstall-problem.txt";

    /// <summary>0, or 1 when something could not be removed.</summary>
    public static int Run(AppHome home)
    {
        using var only = InstanceLock.TryTake(home);
        if (only is null) return Failed(home, ["Agents Monitor is still open. Quit it from its icon in the taskbar corner."]);
        var names = StartOptions.Names(home);
        var log = new Log(home);
        var left = new List<string>();

        void Attempt(string part, string words, Action action)
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
            {
                log.Error(part, e);
                left.Add(words);
            }
        }

        var startup = new StartWithWindows(keys: StartOptions.SignInNames(home, names));
        Attempt("start with Windows", "Start with Windows could not be turned off.", () =>
        {
            if (startup.State != SignInStart.Off) startup.TurnOff();  // an entry for a copy in another folder is that copy's
        });
        Attempt("notifications", "Its entry for Windows notifications could not be removed.", () =>
        {
            using var centre = new NotificationCentre(names);
            centre.Unregister();
        });
        if (!home.MadeUp)
            Attempt("command PATH", "The command could not be removed from PATH.", () => UserPath.Unregister(home));
        // A sign-in that was cut off leaves its login there in plain text.
        Attempt("leftovers", $"A sign-in that was cut off could not be deleted: {home.File("sign-in")}", () =>
        {
            var folder = home.File("sign-in");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        });
        return left.Count == 0 ? 0 : Failed(home, left);
    }

    private static int Failed(AppHome home, IEnumerable<string> lines)
    {
        try { File.WriteAllLines(home.File(Problem), lines); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }  // the setup then says only that it failed
        return 1;
    }
}
