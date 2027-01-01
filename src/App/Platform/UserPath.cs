using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace AgentsMonitor.App;

/// <summary>The user PATH entry for the bundled command, preserving other entries, unexpanded variables and the registry value type.</summary>
internal static class UserPath
{
    private const string Key = "Environment", Name = "Path", Marker = "command-path-added";
    private const string Command = "agents-monitor.exe";

    private static string Bin => Path.Combine(AppContext.BaseDirectory, "bin");

    internal static string CommandPath => Path.Combine(Bin, Command);

    internal static void Register(AppHome home) => Register(home, Bin, null);

    internal static void Register(AppHome home, string bin, RegistryKey? root)
    {
        var marker = home.File(Marker);
        if (bin.Contains(';') || !File.Exists(Path.Combine(bin, Command))) return;
        var registered = ReadMarker(marker);
        if (registered.Length > 0 && Same(registered, bin)) return;
        if (registered.Length > 0) Remove(registered, root);
        Add(bin, root);
        File.WriteAllText(marker, bin);
    }

    internal static void Unregister(AppHome home) => Unregister(home, Bin, null);

    internal static void Unregister(AppHome home, string bin, RegistryKey? root)
    {
        var marker = home.File(Marker);
        var registered = ReadMarker(marker);
        if (registered.Length > 0 && !Same(registered, bin)) Remove(registered, root);
        Remove(bin, root);
        File.Delete(marker);
    }

    internal static bool Found()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return Entries(Environment.GetEnvironmentVariable("PATH") ?? "").Concat(Entries(key is null ? "" : Read(key)))
                .Any(entry => entry.Length > 0 && File.Exists(Path.Combine(Environment.ExpandEnvironmentVariables(Normal(entry)), Command)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return false; }
    }

    /// <param name="root">An isolated registry root in tests.</param>
    internal static void Add(string folder, RegistryKey? root = null)
    {
        if (folder.Contains(';')) return;
        using var key = (root ?? Registry.CurrentUser).CreateSubKey(Key);
        var value = Read(key);
        if (Entries(value).Any(entry => Same(entry, folder))) return;
        var kind = key.GetValueNames().Contains(Name, StringComparer.OrdinalIgnoreCase) ? key.GetValueKind(Name) : RegistryValueKind.ExpandString;
        key.SetValue(Name, value.Length == 0 ? folder : value.EndsWith(';') ? $"{value}{folder};" : $"{value};{folder}", kind);
        if (root is null) Tell();
    }

    internal static void Remove(string folder, RegistryKey? root = null)
    {
        using var key = (root ?? Registry.CurrentUser).OpenSubKey(Key, writable: true);
        if (key is null || Read(key) is not { Length: > 0 } value || !Entries(value).Any(entry => Same(entry, folder))) return;
        var rest = string.Join(';', Entries(value).Where(entry => !Same(entry, folder)));
        if (rest.Length > 0) key.SetValue(Name, rest, key.GetValueKind(Name));
        else key.DeleteValue(Name);
        if (root is null) Tell();
    }

    private static string ReadMarker(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return ""; }
    }

    private static string Read(RegistryKey key) => key.GetValue(Name, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
    private static string[] Entries(string value) => value.Split(';');
    private static string Normal(string entry) => Path.TrimEndingDirectorySeparator(entry.Trim().Trim('"'));
    private static bool Same(string entry, string folder) => Normal(entry).Equals(Normal(folder), StringComparison.OrdinalIgnoreCase);

    // Explorer rereads PATH for terminals opened after this.
    private static void Tell()
    {
        const int everybody = 0xffff, settingChanged = 0x1a, abortIfHung = 2;
        SendMessageTimeout(everybody, settingChanged, 0, "Environment", abortIfHung, 1000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
