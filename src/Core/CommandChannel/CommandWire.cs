using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AgentsMonitor;

internal static class CommandWire
{
    // The line's terminating LF is part of the limit.
    internal const int MaxLineBytes = 4 * 1024 * 1024;
    private static readonly CommandJson Json = new(new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    internal static string Quote(string text) => JsonSerializer.Serialize(text, Json.String);

    internal static async Task<CommandCall> ReadCall(Stream pipe, CancellationToken stop)
    {
        var bytes = await ReadLine(pipe, stop);
        var version = Version(bytes);
        if (version != CommandCall.Version) return new([], null, "") { V = version };
        var call = JsonSerializer.Deserialize(bytes, Json.CommandCall);
        if (call?.Args is null || call.Args.Any(arg => arg is null) || string.IsNullOrEmpty(call.Folder))
            throw new JsonException();
        return call;
    }

    internal static async Task<CommandAnswer> ReadAnswer(Stream pipe, CancellationToken stop)
    {
        var bytes = await ReadLine(pipe, stop);
        var version = Version(bytes);
        if (version != CommandCall.Version) return new() { V = version };
        using var document = JsonDocument.Parse(bytes);
        var json = document.RootElement;
        if (!json.TryGetProperty("exit", out var exit) || !exit.TryGetInt32(out var code) || code is < 0 or > 3 ||
            !json.TryGetProperty("out", out _) || !json.TryGetProperty("err", out _)) throw new JsonException();
        var answer = JsonSerializer.Deserialize(bytes, Json.CommandAnswer);
        return answer is { Out: not null, Err: not null } ? answer : throw new JsonException();
    }

    private static int Version(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var value = document.RootElement;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty("v", out var version) &&
            version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int v) ? v : throw new JsonException();
    }

    internal static Task WriteCall(Stream pipe, CommandCall call, CancellationToken stop) =>
        WriteLine(pipe, call, Json.CommandCall, stop);

    internal static Task WriteAnswer(Stream pipe, CommandAnswer answer, CancellationToken stop) =>
        WriteLine(pipe, answer, Json.CommandAnswer, stop);

    private static async Task WriteLine<T>(Stream pipe, T value, JsonTypeInfo<T> type, CancellationToken stop)
    {
        var line = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(line, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            JsonSerializer.Serialize(json, value, type);
        if (line.WrittenCount >= MaxLineBytes) throw new InvalidDataException();
        line.GetSpan(1)[0] = (byte)'\n';
        line.Advance(1);
        await pipe.WriteAsync(line.WrittenMemory, stop);
    }

    private static async Task<byte[]> ReadLine(Stream pipe, CancellationToken stop)
    {
        using var line = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            while (true)
            {
                int read = await pipe.ReadAsync(buffer.AsMemory(), stop);
                if (read == 0) throw new EndOfStreamException();
                int end = Array.IndexOf(buffer, (byte)'\n', 0, read);
                int count = end < 0 ? read : end;
                if (line.Length + count >= MaxLineBytes || (end >= 0 && end != read - 1)) throw new InvalidDataException();
                line.Write(buffer, 0, count);
                if (end >= 0) return line.ToArray();
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}

[JsonSerializable(typeof(CommandCall))]
[JsonSerializable(typeof(CommandAnswer))]
[JsonSerializable(typeof(string))]
internal sealed partial class CommandJson : JsonSerializerContext;
