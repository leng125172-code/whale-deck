using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static class TavernWorldBookJson
{
    private static readonly string[] EntryFields = ["uid", "key", "keysecondary", "comment", "content", "disable", "constant", "selective", "selectiveLogic", "order", "position", "depth", "role", "displayIndex"];
    private static readonly string[] BookFields = ["name", "description", "entries"];

    public static TavernWorldBookDraft Read(byte[] bytes, string? requestedName)
    {
        if (bytes.Length > TavernWorldBooks.MaximumBytes) throw TavernWorldBooks.Limit();
        try
        {
            var memory = bytes.AsMemory();
            ReadOnlySpan<byte> bom = [239, 187, 191];
            if (memory.Span.StartsWith(bom)) memory = memory[3..];
            using var document = JsonDocument.Parse(memory, new JsonDocumentOptions { MaxDepth = 24 });
            var root = document.RootElement;
            ValidateJson(root, 0);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object) throw TavernWorldBooks.Invalid();
            var result = new List<(int DisplayIndex, TavernWorldEntry Entry)>();
            foreach (var property in entries.EnumerateObject())
            {
                if (result.Count == TavernWorldBooks.MaximumEntries || !int.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid < 0 ||
                    property.Name != uid.ToString(CultureInfo.InvariantCulture) || property.Value.ValueKind != JsonValueKind.Object) throw TavernWorldBooks.Invalid();
                var entry = property.Value;
                if (Number(entry, "uid", uid) != uid) throw TavernWorldBooks.Invalid();
                var displayIndex = Number(entry, "displayIndex", result.Count);
                if (displayIndex is < 0 or > 1000000) throw TavernWorldBooks.Invalid();
                result.Add((displayIndex, new(uid, Keys(entry, "key"), Keys(entry, "keysecondary"), Text(entry, "comment"), Text(entry, "content"),
                    !Boolean(entry, "disable", false), Boolean(entry, "constant", false), Boolean(entry, "selective", true),
                    Number(entry, "selectiveLogic", 0), Number(entry, "order", 100), Number(entry, "position", 0),
                    Number(entry, "depth", 4), Number(entry, "role", 0), Extra(entry, EntryFields))));
            }
            var name = requestedName ?? Text(root, "name");
            var draft = new TavernWorldBookDraft(name.Trim(), Text(root, "description"), result.OrderBy(item => item.DisplayIndex).Select(item => item.Entry).ToArray(), Extra(root, BookFields));
            TavernWorldBooks.Validate(draft);
            return draft;
        }
        catch (JsonException) { throw TavernWorldBooks.Invalid(); }
        catch (InvalidOperationException) { throw TavernWorldBooks.Invalid(); }
    }

    public static byte[] Write(TavernWorldBookDraft draft)
    {
        TavernWorldBooks.Validate(draft);
        var root = Object(draft.Source);
        root["name"] = draft.Name;
        root["description"] = draft.Description ?? "";
        var entries = new JsonObject();
        for (var index = 0; index < draft.Entries!.Length; index++)
        {
            var entry = draft.Entries[index];
            var value = ExportEntry(entry, index);
            entries.Add(entry.Uid.ToString(CultureInfo.InvariantCulture), value);
        }
        root["entries"] = entries;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(root);
        if (bytes.Length > TavernWorldBooks.MaximumBytes) throw TavernWorldBooks.Limit();
        try { using var validation = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 }); }
        catch (JsonException) { throw TavernWorldBooks.Invalid(); }
        return bytes;
    }

    internal static JsonObject ExportEntry(TavernWorldEntry entry, int displayIndex)
    {
        var value = Object(entry.Source);
        value["uid"] = entry.Uid; value["key"] = JsonSerializer.SerializeToNode(entry.Keys); value["keysecondary"] = JsonSerializer.SerializeToNode(entry.SecondaryKeys);
        value["comment"] = entry.Title ?? ""; value["content"] = entry.Content ?? ""; value["disable"] = !entry.Enabled;
        value["constant"] = entry.Constant; value["selective"] = entry.Selective; value["selectiveLogic"] = entry.SelectiveLogic;
        value["order"] = entry.Order; value["position"] = entry.Position; value["depth"] = entry.Depth; value["role"] = entry.Role;
        value["displayIndex"] = displayIndex;
        return value;
    }

    internal static void ValidateJson(JsonElement value, int depth)
    {
        if (depth > 24) throw TavernWorldBooks.Invalid();
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw TavernWorldBooks.Invalid();
                ValidateJson(property.Value, depth + 1);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) ValidateJson(item, depth + 1);
    }

    private static JsonObject Object(JsonElement? source) => source is null ? new() : JsonNode.Parse(source.Value.GetRawText())!.AsObject();
    private static JsonElement? Extra(JsonElement value, string[] excluded)
    {
        var result = new JsonObject();
        foreach (var property in value.EnumerateObject())
            if (!excluded.Contains(property.Name, StringComparer.Ordinal)) result.Add(property.Name, JsonNode.Parse(property.Value.GetRawText()));
        return result.Count == 0 ? null : JsonSerializer.SerializeToElement(result);
    }
    private static string Text(JsonElement value, string key) => !value.TryGetProperty(key, out var child) ? "" : child.GetString() ?? throw TavernWorldBooks.Invalid();
    private static int Number(JsonElement value, string key, int fallback) => !value.TryGetProperty(key, out var child) ? fallback : child.TryGetInt32(out var number) ? number : throw TavernWorldBooks.Invalid();
    private static bool Boolean(JsonElement value, string key, bool fallback) => !value.TryGetProperty(key, out var child) ? fallback : child.GetBoolean();
    private static string[] Keys(JsonElement value, string key) => !value.TryGetProperty(key, out var child) ? [] : child.EnumerateArray()
        .Select(item => item.GetString() ?? throw TavernWorldBooks.Invalid()).ToArray();
}
