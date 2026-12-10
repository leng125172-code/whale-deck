using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static partial class TavernCharacterCard
{
    public const int MaximumBytes = 2 * 1024 * 1024;
    private const int MaximumMetadataBytes = 512 * 1024;
    private const string Spec = "chara_card_v2";
    private const string Version = "2.0";
    private const string Spec3 = "chara_card_v3";
    private static readonly string[] AdditionalText =
        ["creator_notes", "system_prompt", "post_history_instructions", "creator", "character_version"];
    private static readonly string[] PromptText = ["system_prompt", "post_history_instructions"];
    private static readonly string[] EditableKeys =
        ["name", "description", "personality", "scenario", "first_mes", "mes_example", "alternate_greetings"];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static (TavernCharacterDraft Draft, string SourceJson, bool Version3) Read(JsonElement card) => Read(card, null);

    public static TavernCardMetadata? ReadMetadata(string? source)
    {
        if (source is null) return null;
        using var document = JsonDocument.Parse(source);
        var card = document.RootElement;
        return ReadMetadata(card.TryGetProperty("spec", out _) ? card.GetProperty("data") : card);
    }

    public static string? UpdateMetadata(string? source, TavernCardMetadata? metadata)
    {
        if (metadata is null or
            {
                Creator: null, CharacterVersion: null, CreatorNotes: null, EmbeddedTags: null,
                SystemPrompt: null, PostHistoryInstructions: null
            })
            return source;
        var card = source is null ? new JsonObject() : JsonNode.Parse(source)!.AsObject();
        var versioned = card.ContainsKey("spec");
        var data = versioned ? card["data"]!.AsObject() : card;
        ApplyMetadata(data, metadata);
        return Retain(card, versioned);
    }

    public static string? PreserveFormerAvatar(string? sourceJson)
    {
        if (sourceJson is null) return null;
        var root = JsonNode.Parse(sourceJson)!.AsObject();
        if (root["spec"]?.GetValue<string>() != Spec3 || root["data"]?["assets"] is not JsonArray assets)
            return sourceJson;
        var icons = assets.OfType<JsonObject>().Where(item => item["type"]?.GetValue<string>() == "icon").ToArray();
        var primary = icons.Where(item => item["name"]?.GetValue<string>() == "main").ToArray();
        if (primary.Length == 0) return sourceJson;
        var names = icons.Select(item => item["name"]!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var icon in primary)
        {
            if (icon["uri"]!.GetValue<string>() == "ccdefault:")
            {
                assets.Remove(icon);
                continue;
            }
            string name;
            do { name = "original-" + (++index).ToString(System.Globalization.CultureInfo.InvariantCulture); }
            while (!names.Add(name));
            icon["name"] = name;
        }
        return root.ToJsonString(Json);
    }

    internal static (TavernCharacterDraft Draft, string SourceJson, bool Version3) Read(JsonElement card, TavernCardAssets? assets)
    {
        if (card.ValueKind != JsonValueKind.Object)
            throw Invalid();
        var raw = card.GetRawText();
        if (Encoding.UTF8.GetByteCount(raw) > MaximumBytes)
            throw Invalid();
        var versioned = card.TryGetProperty("spec", out _);
        var envelopeDepth = versioned ? 0 : 1;
        var remaining = 20000;
        ValidateTree(card, envelopeDepth, ref remaining);
        var data = card;
        var version3 = false;
        if (versioned)
        {
            var type = (String(card, "spec"), String(card, "spec_version"));
            version3 = type == (Spec3, "3.0");
            if ((!version3 && type != (Spec, Version)) ||
                !card.TryGetProperty("data", out data) || data.ValueKind != JsonValueKind.Object)
                throw Invalid();
        }
        else if (card.TryGetProperty("spec_version", out _))
        {
            throw Invalid();
        }
        foreach (var key in AdditionalText)
            if (data.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.String)
                throw Invalid();
        foreach (var key in PromptText)
            if (data.TryGetProperty(key, out var value)) TavernPromptOverride.Validate(value.GetString()!);
        if (data.TryGetProperty("extensions", out var extensions) && extensions.ValueKind != JsonValueKind.Object)
            throw Invalid();
        if (data.TryGetProperty("character_book", out var book) && book.ValueKind != JsonValueKind.Object)
            throw Invalid();
        if (version3) _ = Strings(data, "group_only_greetings");
        var draft = new TavernCharacterDraft(String(data, "name"), String(data, "description"), String(data, "personality"),
            String(data, "scenario"), String(data, "first_mes"), Strings(data, "alternate_greetings"), String(data, "mes_example"),
            ReadMetadata(data));
        var source = JsonNode.Parse(raw)!.AsObject();
        var metadata = versioned ? source["data"]!.AsObject() : source;
        if (version3 && assets is not null) assets.NormalizeManifest(metadata);
        foreach (var key in EditableKeys) metadata.Remove(key);
        return (draft, Retain(source, versioned), version3);
    }

    public static byte[] Write(TavernCharacterDraft draft, string? source) => Write(draft, source, out _);

    internal static byte[] Write(TavernCharacterDraft draft, string? source, out bool version3, bool forceV3 = false)
    {
        var sourceObject = source is null ? new JsonObject() : JsonNode.Parse(source)!.AsObject();
        var card = sourceObject.ContainsKey("spec") ? sourceObject :
            new JsonObject { ["spec"] = Spec, ["spec_version"] = Version, ["data"] = sourceObject };
        if (forceV3)
        {
            card["spec"] = Spec3;
            card["spec_version"] = "3.0";
        }
        version3 = card["spec"]!.GetValue<string>() == Spec3;
        var data = card["data"]!.AsObject();
        data["name"] = draft.Name;
        data["description"] = draft.Description;
        data["personality"] = draft.Personality;
        data["scenario"] = draft.Scenario;
        data["first_mes"] = draft.Greeting;
        data["mes_example"] = draft.ExampleDialogue;
        data["alternate_greetings"] = new JsonArray((draft.AlternateGreetings ?? [])
            .Select(greeting => (JsonNode?)JsonValue.Create(greeting)).ToArray());
        if (draft.Metadata is not null) ApplyMetadata(data, draft.Metadata);
        foreach (var key in AdditionalText)
            if (!data.ContainsKey(key)) data[key] = "";
        if (!data.ContainsKey("tags")) data["tags"] = new JsonArray();
        if (!data.ContainsKey("extensions")) data["extensions"] = new JsonObject();
        if (version3 && !data.ContainsKey("group_only_greetings")) data["group_only_greetings"] = new JsonArray();
        var export = JsonSerializer.SerializeToUtf8Bytes(card, Json);
        if (export.Length > MaximumBytes)
            throw new ArgumentException("TAVERN_CHARACTER_CARD_EXPORT_TOO_LARGE");
        return export;
    }

    private static string Retain(JsonObject source, bool versioned)
    {
        var retained = source.ToJsonString(Json);
        // Embedded regex has its own bounded portable budget. Other opaque metadata
        // retains its original allowance; final card export still has a two MiB limit.
        if (Encoding.UTF8.GetByteCount(retained) - RegexMetadataBytes(source, versioned) > MaximumMetadataBytes)
            throw new ArgumentException("TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE");
        // Leave room for the current editable fields and V2 defaults on export.
        var remaining = 19900;
        using var retainedDocument = JsonDocument.Parse(retained);
        ValidateTree(retainedDocument.RootElement, versioned ? 0 : 1, ref remaining);
        return retained;
    }

    private static TavernCardMetadata ReadMetadata(JsonElement data) => new(
        OptionalString(data, "creator"), OptionalString(data, "character_version"), OptionalString(data, "creator_notes"),
        data.TryGetProperty("tags", out _) ? Strings(data, "tags") : null,
        OptionalString(data, "system_prompt"), OptionalString(data, "post_history_instructions"));

    private static void ApplyMetadata(JsonObject data, TavernCardMetadata metadata)
    {
        if (metadata.Creator is not null) data["creator"] = metadata.Creator;
        if (metadata.CharacterVersion is not null) data["character_version"] = metadata.CharacterVersion;
        if (metadata.CreatorNotes is not null) data["creator_notes"] = metadata.CreatorNotes;
        if (metadata.SystemPrompt is not null) data["system_prompt"] = metadata.SystemPrompt;
        if (metadata.PostHistoryInstructions is not null) data["post_history_instructions"] = metadata.PostHistoryInstructions;
        if (metadata.EmbeddedTags is { } tags)
            data["tags"] = new JsonArray(tags.Select(tag => (JsonNode?)JsonValue.Create(tag)).ToArray());
    }

    private static string? OptionalString(JsonElement owner, string key) =>
        owner.TryGetProperty(key, out var value) ? value.GetString() : null;

    private static string String(JsonElement owner, string key) =>
        owner.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : throw Invalid();

    private static string[] Strings(JsonElement owner, string key)
    {
        if (!owner.TryGetProperty(key, out var array)) return [];
        if (array.ValueKind != JsonValueKind.Array)
            throw Invalid();
        return [.. array.EnumerateArray().Select(value =>
            value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : throw Invalid())];
    }

    private static void ValidateTree(JsonElement node, int depth, ref int remaining)
    {
        if (depth > 32 || --remaining < 0)
            throw Invalid();
        if (node.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in node.EnumerateObject())
            {
                if (!keys.Add(value.Name)) throw Invalid();
                ValidateTree(value.Value, depth + 1, ref remaining);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in node.EnumerateArray())
                ValidateTree(value, depth + 1, ref remaining);
        }
    }

    private static ArgumentException Invalid() => new("TAVERN_CHARACTER_CARD_INVALID");
}
