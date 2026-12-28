using System.IO;
using System.Security;
using AgentsMonitor.Platform;

namespace AgentsMonitor.App;

/// <summary>`--cleanup`, for the uninstaller: undoes what the app set up outside its own folders. Accounts and settings are the user's and stay.</summary>
internal static class Cleanup
{
    /// <summary>0, or 1 when something could not be removed.</summary>
    public static int Run(AppHome home)
    {
        using var only = InstanceLock.TryTake(home);
        if (only is null) return 1;
        var names = StartOptions.Names(home);
        var log = new Log(home);
        var left = 0;

        void Attempt(string part, Action action)
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
            {
                log.Error(part, e);
                left = 1;
            }
        }

        var startup = new StartWithWindows(keys: StartOptions.SignInNames(home, names));
        Attempt("start with Windows", () =>
        {
            if (startup.State != SignInStart.Off) startup.TurnOff();  // an entry for a copy in another folder is that copy's
        });
        Attempt("notifications", () =>
        {
            using var centre = new NotificationCentre(names);
            centre.Unregister();
        });
        // A sign-in that was cut off leaves its login there in plain text.
        Attempt("leftovers", () =>
        {
            var folder = home.File("sign-in");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        });
        return left;
    }
}
