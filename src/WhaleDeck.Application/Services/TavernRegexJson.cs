using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static class TavernRegexJson
{
    public static TavernRegexScript[] Read(byte[] bytes)
    {
        if (bytes.Length > TavernRegex.MaximumTextBytes) throw new ArgumentException("TAVERN_REGEX_LIMIT");
        try
        {
            using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 32 });
            Unique(document.RootElement);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scripts", out var array))
            {
                if (!root.TryGetProperty("schemaVersion", out var version) || !version.TryGetInt32(out var schema) || schema != 1) throw TavernRegexSettingsService.Invalid();
                root = array;
            }
            var rows = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
            if (rows.Length > TavernRegexSettingsService.MaximumScripts) throw TavernRegexSettingsService.Invalid();
            var result = rows.Select(ReadScript).ToArray(); TavernRegex.Validate(new(result, [], [])); return result;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw new ArgumentException("TAVERN_REGEX_INVALID", error); }
    }

    private static TavernRegexScript ReadScript(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) throw TavernRegexSettingsService.Invalid();
        string Text(string name, string fallback = "") => row.TryGetProperty(name, out var value) ? value.GetString() ?? throw TavernRegexSettingsService.Invalid() : fallback;
        bool Flag(string name) => row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null && value.GetBoolean();
        int? Number(string name) => row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;
        string[] Strings(string name) => row.TryGetProperty(name, out var value) ? value.EnumerateArray().Select(item => item.GetString() ?? throw TavernRegexSettingsService.Invalid()).ToArray() : [];
        var id = Text("id"); if (id.Length == 0) id = Guid.NewGuid().ToString("D");
        return new(id, Text("scriptName"), Text("findRegex"), Text("replaceString"), Strings("trimStrings"),
            row.TryGetProperty("placement", out var placement) ? placement.EnumerateArray().Select(item => item.GetInt32()).ToArray() : [],
            Flag("disabled"), Flag("markdownOnly"), Flag("promptOnly"), Flag("runOnEdit"), Number("substituteRegex") ?? 0,
            Number("minDepth"), Number("maxDepth"), row.Clone());
    }

    public static byte[] Write(TavernRegexScript[] scripts)
    {
        try { return WriteCore(scripts); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { throw new ArgumentException("TAVERN_REGEX_INVALID", error); }
    }

    private static byte[] WriteCore(TavernRegexScript[] scripts)
    {
        TavernRegex.Validate(new(scripts, [], []));
        var array = new JsonArray();
        foreach (var rule in scripts)
        {
            foreach (var text in new[] { rule.Id, rule.ScriptName, rule.FindRegex, rule.ReplaceString }.Concat(rule.TrimStrings)) ValidateText(text);
            if (rule.Source is { ValueKind: not JsonValueKind.Object }) throw TavernRegexSettingsService.Invalid();
            if (rule.Source is { } original) Unique(original);
            var row = rule.Source is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
            row["id"] = rule.Id; row["scriptName"] = rule.ScriptName; row["findRegex"] = rule.FindRegex; row["replaceString"] = rule.ReplaceString;
            row["trimStrings"] = JsonSerializer.SerializeToNode(rule.TrimStrings); row["placement"] = JsonSerializer.SerializeToNode(rule.Placement);
            row["disabled"] = rule.Disabled; row["markdownOnly"] = rule.MarkdownOnly; row["promptOnly"] = rule.PromptOnly;
            row["runOnEdit"] = rule.RunOnEdit; row["substituteRegex"] = rule.SubstituteRegex;
            row["minDepth"] = rule.MinDepth; row["maxDepth"] = rule.MaxDepth; array.Add(row);
        }
        var result = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["schemaVersion"] = 1, ["scripts"] = array });
        if (result.Length > TavernRegex.MaximumTextBytes) throw new ArgumentException("TAVERN_REGEX_LIMIT");
        using var roundtrip = JsonDocument.Parse(result, new() { MaxDepth = 32 });
        Unique(roundtrip.RootElement);
        return result;
    }

    private static void Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject())
            { ValidateText(field.Name); if (!names.Add(field.Name)) throw TavernRegexSettingsService.Invalid(); Unique(field.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) Unique(item);
        else if (value.ValueKind == JsonValueKind.String) ValidateText(value.GetString()!);
    }

    private static void ValidateText(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\0') throw TavernRegexSettingsService.Invalid();
            if (!char.IsSurrogate(text[index])) continue;
            if (!char.IsHighSurrogate(text[index]) || ++index >= text.Length || !char.IsLowSurrogate(text[index]))
                throw TavernRegexSettingsService.Invalid();
        }
    }
}
