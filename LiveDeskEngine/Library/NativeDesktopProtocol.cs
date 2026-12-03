using System.Text.Json;

namespace LiveDeskEngine.Library;

internal sealed class NativeDesktopProtocol(Stream stream)
{
    internal const int Version = 1;
    private const int ReplyLimit = 64 * 1024;
    private int sequence;

    internal async Task<JsonElement> Send<T>(string command, T payload, CancellationToken token)
    {
        int id = ++sequence;
        var body = JsonSerializer.SerializeToElement(payload);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("id", id);
            json.WriteString("cmd", command);
            foreach (var member in body.EnumerateObject()) member.WriteTo(json);
            json.WriteEndObject();
        }
        buffer.WriteByte((byte)'\n');
        await stream.WriteAsync(buffer.ToArray(), token);
        await stream.FlushAsync(token);

        using var response = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(), token);
            if (read == 0) throw new InvalidDataException("Native desktop host closed the connection.");
            int end = Array.IndexOf(chunk, (byte)'\n', 0, read);
            int length = end < 0 ? read : end;
            if (response.Length + length > ReplyLimit)
                throw new InvalidDataException("Native desktop host reply exceeds the limit.");
            response.Write(chunk, 0, length);
            if (end < 0) continue;
            // Each request is serialized; the server must not send unsolicited frames.
            if (end != read - 1) throw new InvalidDataException("Unexpected extra native desktop response.");
            return ParseReply(response.ToArray(), id);
        }
    }

    private static JsonElement ParseReply(byte[] bytes, int id)
    {
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("id", out var responseId) || responseId.ValueKind != JsonValueKind.Number ||
            !responseId.TryGetInt32(out int actualId) || id != actualId ||
            !root.TryGetProperty("ok", out var success) || success.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Invalid native desktop host reply.");
        if (!success.GetBoolean())
        {
            string? message = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("message", out var detail) && detail.ValueKind == JsonValueKind.String
                ? detail.GetString() : null;
            throw new InvalidDataException(message is null ? "Native desktop host rejected the request." :
                "Native desktop host: " + message[..Math.Min(message.Length, 500)]);
        }
        return root.TryGetProperty("result", out var result) ? result.Clone() : default;
    }

    internal static string FindOutput(JsonElement outputs, string screenName)
    {
        const string prefix = @"\\.\";
        string name = screenName.StartsWith(prefix, StringComparison.Ordinal) ? screenName[prefix.Length..] : screenName;
        if (outputs.ValueKind == JsonValueKind.Array)
            foreach (var output in outputs.EnumerateArray())
                if (output.ValueKind == JsonValueKind.Object && output.TryGetProperty("name", out var property) &&
                    property.ValueKind == JsonValueKind.String && property.GetString() is { } actual &&
                    string.Equals(actual, name, StringComparison.OrdinalIgnoreCase))
                    return actual;
        throw new InvalidDataException("The selected monitor is not available in the native desktop host.");
    }
}
