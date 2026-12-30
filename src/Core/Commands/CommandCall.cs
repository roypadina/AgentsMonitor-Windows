using System.Text.Json.Serialization;

namespace AgentsMonitor;

public sealed record CommandCall(
    [property: JsonPropertyName("args")] string[] Args,
    [property: JsonPropertyName("input")] string? Input,
    [property: JsonPropertyName("folder")] string Folder)
{
    public const int Version = 1;
    [JsonPropertyName("v")] public int V { get; init; } = Version;

    internal bool Json => Options.Contains("--json", StringComparer.Ordinal);
    internal IEnumerable<string> Options => Args.TakeWhile(arg => arg != "--");
}

public sealed record CommandAnswer(
    [property: JsonPropertyName("out")] string Out = "",
    [property: JsonPropertyName("err")] string Err = "",
    [property: JsonPropertyName("exit")] int Exit = 0)
{
    [JsonPropertyName("v")] public int V { get; init; }
        = CommandCall.Version;

    internal static CommandAnswer Error(CommandCall? call, int exit, string code, string message) =>
        call?.Json == true
            ? new(Err: "{\"error\":{\"code\":" + CommandValue.Quote(code) + ",\"message\":" + CommandValue.Quote(message) + "}}\n", Exit: exit)
            : new(Err: $"agents-monitor: {message}\n", Exit: exit);

    internal static CommandAnswer Busy(CommandCall? call = null) => Error(call, 1, "busy", "Agents Monitor is busy. Try again.");
    internal static CommandAnswer Restart(CommandCall? call = null) => Error(call, 1, "failed", "Please restart Agents Monitor.");
}
