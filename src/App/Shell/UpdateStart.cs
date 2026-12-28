using System.IO;
using System.Text.Json;
using PadinaKit;

namespace AgentsMonitor.App;

/// <summary>Setup's message to the lock owner. It can outlive the event and be read by the next copy.</summary>
internal sealed record UpdateStart(UpdateOutcome? Outcome, bool Silent, bool Install)
{
    private const string Prefix = "update-start-";

    public string Leave(AppHome home)
    {
        var file = home.File(Prefix + Guid.NewGuid().ToString("N") + ".json");
        var writing = file + ".tmp";
        try
        {
            File.WriteAllText(writing, JsonSerializer.Serialize(this));
            File.Move(writing, file);
            return file;
        }
        finally { File.Delete(writing); }
    }

    public static string[] Pending(AppHome home) =>
        Directory.EnumerateFiles(home.Data, Prefix + "*.json").OrderBy(File.GetLastWriteTimeUtc).ToArray();

    public static UpdateStart Read(string file) => JsonSerializer.Deserialize<UpdateStart>(File.ReadAllText(file))
        ?? throw new InvalidDataException("Missing update start.");
}
