using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static class TavernCharacterBook
{
    // Entry-local provenance survives copy/reorder without looking up a reused UID.
    private const string OriginalEntry = "whaledeck_character_book_entry";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly (string Native, string Card)[] Extensions =
    [
        ("excludeRecursion", "exclude_recursion"), ("preventRecursion", "prevent_recursion"), ("delayUntilRecursion", "delay_until_recursion"),
        ("probability", "probability"), ("useProbability", "useProbability"), ("outletName", "outlet_name"),
        ("group", "group"), ("groupOverride", "group_override"), ("groupWeight", "group_weight"), ("scanDepth", "scan_depth"),
        ("caseSensitive", "case_sensitive"), ("matchWholeWords", "match_whole_words"), ("useGroupScoring", "use_group_scoring"),
        ("automationId", "automation_id"), ("vectorized", "vectorized"), ("sticky", "sticky"), ("cooldown", "cooldown"), ("delay", "delay"),
        ("matchPersonaDescription", "match_persona_description"), ("matchCharacterDescription", "match_character_description"),
        ("matchCharacterPersonality", "match_character_personality"), ("matchCharacterDepthPrompt", "match_character_depth_prompt"),
        ("matchScenario", "match_scenario"), ("matchCreatorNotes", "match_creator_notes"), ("triggers", "triggers"), ("ignoreBudget", "ignore_budget"),
        ("characterFilter", "character_filter"), ("whaledeckCharacterFilter", "whaledeck_character_filter")
    ];

    public static JsonElement? Embedded(string? source)
    {
        if (source is null) return null;
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        var data = root.TryGetProperty("spec", out _) ? root.GetProperty("data") : root;
        return data.TryGetProperty("character_book", out var book) ? book.Clone() : null;
    }

    public static TavernWorldBookDraft Read(JsonElement book, string name)
    {
        try
        {
            TavernWorldBookJson.ValidateJson(book, 0);
            if (book.ValueKind != JsonValueKind.Object || book.GetProperty("entries").ValueKind != JsonValueKind.Array)
                throw TavernWorldBooks.Invalid();
            if (book.TryGetProperty("extensions", out var bookExtensions) && bookExtensions.ValueKind != JsonValueKind.Object)
                throw TavernWorldBooks.Invalid();
            var root = JsonNode.Parse(book.GetRawText())!.AsObject();
            _ = Object(root["extensions"]);
            var entries = new JsonObject();
            var index = 0;
            foreach (var entry in book.GetProperty("entries").EnumerateArray())
            {
                if (index == TavernWorldBooks.MaximumEntries || entry.ValueKind != JsonValueKind.Object) throw TavernWorldBooks.Invalid();
                if (entry.TryGetProperty("extensions", out var entryExtensions) && entryExtensions.ValueKind != JsonValueKind.Object)
                    throw TavernWorldBooks.Invalid();
                var original = JsonNode.Parse(entry.GetRawText())!.AsObject();
                var extensions = Object(original["extensions"]);
                var uid = Number(original, "id", index);
                if (uid < 0 || entries.ContainsKey(uid.ToString(CultureInfo.InvariantCulture))) throw TavernWorldBooks.Invalid();
                var position = original["position"]?.GetValue<string>();
                if (position is not (null or "before_char" or "after_char")) throw TavernWorldBooks.Invalid();
                var mapped = new JsonObject
                {
                    ["uid"] = uid,
                    ["key"] = JsonNode.Parse(entry.GetProperty("keys").GetRawText()),
                    ["keysecondary"] = original["secondary_keys"]?.DeepClone() ?? new JsonArray(),
                    ["content"] = entry.GetProperty("content").GetString() ?? throw TavernWorldBooks.Invalid(),
                    ["comment"] = Text(original, "comment"),
                    ["disable"] = !entry.GetProperty("enabled").GetBoolean(),
                    ["constant"] = Boolean(original, "constant", false),
                    ["selective"] = Boolean(original, "selective", false),
                    ["order"] = entry.GetProperty("insertion_order").GetInt32(),
                    ["position"] = Number(extensions, "position", position == "before_char" ? 0 : 1),
                    ["depth"] = Number(extensions, "depth", 4),
                    ["role"] = Number(extensions, "role", 0),
                    ["selectiveLogic"] = Number(extensions, "selectiveLogic", 0),
                    ["displayIndex"] = Number(extensions, "display_index", index),
                    ["extensions"] = extensions,
                    [OriginalEntry] = original
                };
                foreach (var (native, card) in Extensions)
                    if (extensions.TryGetPropertyValue(card, out var value)) mapped[native] = value?.DeepClone();
                foreach (var key in new[] { "id", "keys", "secondary_keys", "comment", "content", "enabled", "constant", "selective", "insertion_order", "position", "extensions" })
                    original.Remove(key);
                entries.Add(uid.ToString(CultureInfo.InvariantCulture), mapped);
                index++;
            }
            root.Remove("entries"); // Unknown book fields are retained without duplicating every entry body.
            var converted = new JsonObject
            {
                ["name"] = name,
                ["description"] = Text(root, "description"),
                ["entries"] = entries,
                ["originalData"] = root
            };
            var draft = TavernWorldBookJson.Read(JsonSerializer.SerializeToUtf8Bytes(converted, Json), name);
            _ = TavernWorldBookJson.Write(draft);
            return draft;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw TavernWorldBooks.Invalid(); }
    }

    public static JsonObject Write(TavernWorldBookDraft draft)
    {
        TavernWorldBooks.Validate(draft);
        var source = Object(draft.Source);
        var root = source["originalData"] is JsonObject original ? (JsonObject)original.DeepClone() : new();
        foreach (var property in source)
            if (property.Key != "originalData") root[property.Key] = property.Value?.DeepClone();
        root["name"] = draft.Name; root["description"] = draft.Description ?? "";
        root["extensions"] = Object(root["extensions"]);
        var entries = new JsonArray();
        foreach (var entry in draft.Entries!)
        {
            var extra = Object(entry.Source);
            var value = extra[OriginalEntry] is JsonObject old ? (JsonObject)old.DeepClone() : new();
            foreach (var property in extra)
                if (property.Key != OriginalEntry) value[property.Key] = property.Value?.DeepClone();
            var extensions = Object(value["extensions"]);
            foreach (var (native, card) in Extensions)
                if (extra.TryGetPropertyValue(native, out var setting)) extensions[card] = setting?.DeepClone();
            extensions["position"] = entry.Position; extensions["depth"] = entry.Depth; extensions["role"] = entry.Role;
            extensions["selectiveLogic"] = entry.SelectiveLogic; extensions["display_index"] = entries.Count;
            value["id"] = entry.Uid; value["keys"] = JsonSerializer.SerializeToNode(entry.Keys);
            value["secondary_keys"] = JsonSerializer.SerializeToNode(entry.SecondaryKeys);
            value["comment"] = entry.Title ?? ""; value["content"] = entry.Content ?? "";
            value["enabled"] = entry.Enabled; value["constant"] = entry.Constant; value["selective"] = entry.Selective;
            value["insertion_order"] = entry.Order; value["position"] = entry.Position == 0 ? "before_char" : "after_char";
            value["extensions"] = extensions;
            entries.Add(value);
        }
        root["entries"] = entries;
        return root;
    }

    public static byte[] Apply(byte[] card, TavernWorldBook? primary, bool bindingKnown)
    {
        if (!bindingKnown) return card;
        var root = JsonNode.Parse(card)!.AsObject();
        var data = root["data"]!.AsObject();
        var extensions = Object(data["extensions"]);
        if (primary is null) { data.Remove("character_book"); extensions.Remove("world"); }
        else { data["character_book"] = Write(primary.Draft); extensions["world"] = primary.Draft.Name; }
        data["extensions"] = extensions;
        var result = JsonSerializer.SerializeToUtf8Bytes(root, Json);
        if (result.Length > TavernCharacterCard.MaximumBytes) throw new ArgumentException("TAVERN_CHARACTER_CARD_EXPORT_TOO_LARGE");
        using var document = JsonDocument.Parse(result);
        _ = TavernCharacterCard.Read(document.RootElement); // Never return a card our bounded reader cannot import.
        return result;
    }

    private static JsonObject Object(JsonElement? value) => value is null ? new() : Object(JsonNode.Parse(value.Value.GetRawText()));
    private static JsonObject Object(JsonNode? value) => value is null ? new() : value is JsonObject obj ? (JsonObject)obj.DeepClone() : throw TavernWorldBooks.Invalid();
    private static int Number(JsonObject value, string key, int fallback) => value[key] is null ? fallback : value[key]!.GetValue<int>();
    private static string Text(JsonObject value, string key) => value[key] is null ? "" : value[key]!.GetValue<string>();
    private static bool Boolean(JsonObject value, string key, bool fallback) => value[key] is null ? fallback : value[key]!.GetValue<bool>();
}
