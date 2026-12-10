using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static partial class TavernCharacterCard
{
    // A missing field is distinct from an explicitly empty list during card replacement.
    public static TavernRegexScript[]? ReadRegex(string? source)
    {
        if (source is null) return null;
        var root = JsonNode.Parse(source)!.AsObject();
        var data = root.ContainsKey("spec") ? root["data"]!.AsObject() : root;
        if (data["extensions"] is not JsonObject extensions || !extensions.ContainsKey("regex_scripts")) return null;
        if (extensions["regex_scripts"] is null) return [];
        if (extensions["regex_scripts"] is not JsonArray scripts) throw TavernRegexSettingsService.Invalid();
        if (scripts.Count > TavernRegexSettingsService.MaximumScripts) throw TavernRegexSettingsService.Invalid();
        for (var index = 0; index < scripts.Count; index++)
        {
            if (scripts[index] is not JsonObject row) throw TavernRegexSettingsService.Invalid();
            if (row["id"] is null || row["id"] is JsonValue value && value.TryGetValue<string>(out var id) && id.Length == 0)
            {
                // Legacy cards without IDs must expose stable identities across reads and
                // moves, without performing a write or granting execution on a GET.
                var bytes = Encoding.UTF8.GetBytes(index.ToString(CultureInfo.InvariantCulture) + ":" + row.ToJsonString(Json));
                row["id"] = "embedded-" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            }
        }
        var result = TavernRegexJson.Read(Encoding.UTF8.GetBytes(scripts.ToJsonString(Json)));
        TavernRegexSettingsService.Validate(new(0, false, result));
        return result;
    }

    public static string WithRegex(TavernCharacterDraft draft, string? source, TavernRegexScript[] scripts)
    {
        using var portable = JsonDocument.Parse(TavernRegexJson.Write(scripts));
        var root = source is null ? new JsonObject() : JsonNode.Parse(source)!.AsObject();
        var versioned = root.ContainsKey("spec");
        var data = versioned ? root["data"]!.AsObject() : root;
        if (data["extensions"] is null) data["extensions"] = new JsonObject();
        if (data["extensions"] is not JsonObject extensions) throw Invalid();
        extensions["regex_scripts"] = JsonNode.Parse(portable.RootElement.GetProperty("scripts").GetRawText());
        var retained = Retain(root, versioned);
        _ = Write(draft, retained); // Reject the whole write if a complete card could no longer be exported.
        return retained;
    }

    private static int RegexMetadataBytes(JsonObject root, bool versioned)
    {
        var data = versioned ? root["data"]!.AsObject() : root;
        if (data["extensions"] is not JsonObject extensions || extensions["regex_scripts"] is not JsonArray scripts) return 0;
        var bytes = Encoding.UTF8.GetByteCount(scripts.ToJsonString(Json));
        if (bytes > TavernRegex.MaximumTextBytes) throw new ArgumentException("TAVERN_REGEX_LIMIT");
        return bytes;
    }
}
