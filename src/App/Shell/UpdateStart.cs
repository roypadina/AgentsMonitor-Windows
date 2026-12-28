using System.IO;
using System.Text.Json;
using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>Setup's message to the lock owner. It can outlive the event and be read by the next copy.</summary>
internal sealed record UpdateStart(UpdateOutcome? Outcome, bool Silent, bool Install)
{
    private const string Prefix = "update-start-";
    private const string InstallPrefix = Prefix + "install-";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public string Leave(AppHome home)
    {
        var prefix = Install && Outcome is null ? InstallPrefix : Prefix;
        var file = home.File(prefix + Guid.NewGuid().ToString("N") + ".json");
        var writing = file + ".tmp";
        try
        {
            File.WriteAllText(writing, JsonSerializer.Serialize(this));
            File.Move(writing, file);
            return file;
        }
        finally { File.Delete(writing); }
    }

    public static string[] Pending(AppHome home, DateTimeOffset now)
    {
        foreach (var file in Directory.EnumerateFiles(home.Data, Prefix + "*.tmp"))
        {
            if (!Expired(file, now)) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }  // a later start can try again
        }
        return Directory.EnumerateFiles(home.Data, Prefix + "*.json").OrderBy(File.GetLastWriteTimeUtc).ToArray();
    }

    public static UpdateStart? Read(string file, DateTimeOffset now)
    {
        var expired = Expired(file, now);
        if (expired && Path.GetFileName(file).StartsWith(InstallPrefix, StringComparison.Ordinal))
        {
            File.Delete(file);
            return null;
        }
        var request = JsonSerializer.Deserialize<UpdateStart>(File.ReadAllText(file))
            ?? throw new InvalidDataException("Missing update start.");
        if (!expired || !request.Install) return request;
        // Older starts used the same file name for either request. Keep any outcome they left.
        if (request.Outcome is not null) return request with { Install = false };
        File.Delete(file);
        return null;
    }

    private static bool Expired(string file, DateTimeOffset now) => now - File.GetLastWriteTimeUtc(file) > Lifetime;
}
