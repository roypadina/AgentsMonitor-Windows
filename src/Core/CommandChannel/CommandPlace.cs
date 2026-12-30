using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AgentsMonitor;

public static class CommandPlace
{
    public const string HomeVariable = "AGENTSMONITOR_HOME";
    public const string StateFileName = "command-state.json";
    /// <summary>The app's own lock of every version: another name would let an old and a new copy run side by side.</summary>
    public const string LockFileName = "running.lock";

    public static AppHome Home(string? folder, bool debugBuild)
    {
        if (folder is not null) return AppHome.Test(folder);
        if (debugBuild) throw new ArgumentException($"This is a debug build. Set {HomeVariable} to a folder in the temp folder.");
        return AppHome.Real();
    }

    internal static string TestFolder(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException();
            var temp = Resolve(Path.GetTempPath());
            var full = Resolve(folder);
            if (Under(full, temp) && (!TryAttributes(full, out var attrs) || attrs.HasFlag(FileAttributes.Directory)))
                return full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        throw new ArgumentException($"A made-up home must be in the temp folder. Check {HomeVariable}.");
    }

    internal static string ChildFolder(string parent, string name)
    {
        try
        {
            var child = Resolve(Path.Combine(parent, name));
            if (Under(child, parent) && (!TryAttributes(child, out var attrs) || attrs.HasFlag(FileAttributes.Directory)))
                return child;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        throw new ArgumentException("The made-up data and user folders must stay inside the made-up home.");
    }

    internal static bool Under(string path, string parent) =>
        path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, Comparison) &&
        !path.Equals(parent, Comparison);

    internal static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Resolve each path component, including a junction anywhere above a path that does not exist yet.
    internal static string Resolve(string path, int links = 0)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows())
        {
            if (full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) full = @"\\" + full[8..];
            else if (full.StartsWith(@"\\?\", StringComparison.Ordinal) && full.Length >= 7 && full[5] == ':') full = full[4..];
        }
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!TryAttributes(current, out var attrs) || !attrs.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (links >= 40) throw new IOException("Too many links.");
            FileSystemInfo entry = attrs.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(current) : new FileInfo(current);
            current = Resolve(entry.ResolveLinkTarget(false)?.FullName ?? throw new IOException("Cannot resolve a link."), links + 1);
        }
        return current;
    }

    private static bool TryAttributes(string path, out FileAttributes attrs)
    {
        try { attrs = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        attrs = 0;
        return false;
    }

    public static string PipeName(AppHome home)
    {
        var data = Resolve(home.Data);
        if (home.MadeUp && !data.Equals(home.Data, Comparison)) throw new IOException("The made-up data folder moved.");
        var who = "";
        if (OperatingSystem.IsWindows())
        {
            using var user = WindowsIdentity.GetCurrent();
            who = user.User?.Value ?? throw new IOException("No Windows user SID.");
            data = data.ToUpperInvariant();
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
        // Windows can use the full name. Unix named pipes have shorter paths and verify the uid themselves.
        return OperatingSystem.IsWindows() ? $"AgentsMonitor-{who}-{hash}" : "am-" + hash[..16];
    }
}
