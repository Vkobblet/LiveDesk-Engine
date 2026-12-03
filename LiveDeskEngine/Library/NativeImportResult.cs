using System.Text.Json;

namespace LiveDeskEngine.Library;

internal sealed record NativeImportResult(bool Written, string[] Restrictions)
{
    internal static NativeImportResult Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 48 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) ||
            format.ValueKind != JsonValueKind.String || format.GetString() != "rinka.import-report" ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int revision) || revision != 1 ||
            !root.TryGetProperty("written", out var written) || written.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
            status.GetString() is not ("supported" or "partial" or "unsupported"))
            throw new InvalidDataException("Неизвестный формат ответа нативного рендерера.");

        var restrictions = new List<string>();
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || String(item, "status") == "supported") continue;
                restrictions.Add(String(item, "name") ?? "Объект сцены");
                if (item.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Array)
                    foreach (var note in notes.EnumerateArray().Where(note => note.ValueKind == JsonValueKind.String).Take(5))
                        restrictions.Add("  " + note.GetString());
                if (restrictions.Count >= 30) break;
            }
        }
        if (restrictions.Count == 0 && (status.GetString() != "supported" || !written.GetBoolean()))
            restrictions.Add("Нативный движок не подтвердил импорт без ограничений.");
        return new(written.GetBoolean(), restrictions.ToArray());
    }

    private static string? String(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
