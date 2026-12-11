using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

// Portable data only: neither imported regex metadata nor template text executes here.
public static class TavernTemplatePresetJson
{
    public const int MaximumBytes = 128 * 1024;
    private static readonly JsonSerializerOptions Portable = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static TavernContextPreset ReadContext(Guid id, byte[] bytes, CancellationToken token = default)
        => Guard(() => ReadContextCore(id, bytes, token));

    private static TavernContextPreset ReadContextCore(Guid id, byte[] bytes, CancellationToken token)
    {
        var (source, row, name) = Read(bytes, token);
        if (!row.ContainsKey("story_string")) throw Invalid();
        if (!row.ContainsKey("story_string_position"))
        {
            var story = row["story_string"]?.GetValue<string>() ?? "";
            story = Anchor(story, "anchorBefore", true); story = Anchor(story, "anchorAfter", false);
            row["story_string"] = story;
        }
        if (row["story_string_role"] is { } role)
            row["story_string_role"] = role.GetValue<int>() switch { 0 => "system", 1 => "user", 2 => "assistant", _ => throw Invalid() };
        if (!row.ContainsKey("use_stop_strings")) row["use_stop_strings"] = false;
        var definition = Deserialize<TavernContextTemplate>(row);
        var result = new TavernContextPreset(id, name, definition, source);
        TavernTemplateSettingsService.Validate(new() { ContextPresets = [result] }, token);
        return result;
    }
    public static TavernInstructPreset ReadInstruct(Guid id, byte[] bytes, CancellationToken token = default)
        => Guard(() => ReadInstructCore(id, bytes, token));

    private static TavernInstructPreset ReadInstructCore(Guid id, byte[] bytes, CancellationToken token)
    {
        var (source, row, name) = Read(bytes, token);
        if (!row.ContainsKey("input_sequence") && !row.ContainsKey("output_sequence") && !row.ContainsKey("system_sequence")) throw Invalid();
        if (row.TryGetPropertyValue("separator_sequence", out var separator)) row["output_suffix"] = separator?.DeepClone() ?? JsonValue.Create("");
        if (row.TryGetPropertyValue("names", out var legacy))
            row["names_behavior"] = legacy?.GetValue<bool>() == true ? "always" : row["names_force_groups"]?.GetValue<bool>() == true ? "force" : "none";
        var definition = Deserialize<TavernInstructSettings>(row);
        var result = new TavernInstructPreset(id, name, definition, source);
        TavernTemplateSettingsService.Validate(new() { InstructPresets = [result] }, token);
        return result;
    }
    private static T Deserialize<T>(JsonObject row)
    {
        try { return row.Deserialize<T>(Portable) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
    }
    public static TavernSystemPromptPreset ReadSystemPrompt(Guid id, byte[] bytes, CancellationToken token = default)
        => Guard(() =>
        {
            var (source, row, name) = Read(bytes, token);
            if (!row.ContainsKey("content")) throw Invalid();
            var result = new TavernSystemPromptPreset(id, name, Deserialize<TavernSystemPromptTemplate>(row), source);
            TavernTemplateSettingsService.Validate(new() { SystemPromptPresets = [result] }, token);
            return result;
        });
    private static (string Source, JsonObject Row, string Name) Read(byte[] bytes, CancellationToken token)
    {
        if (bytes.Length > MaximumBytes) throw Limit();
        try
        {
            using var document = JsonDocument.Parse(bytes, new() { MaxDepth = 32 });
            ValidateSource(document.RootElement.GetRawText(), token);
            var source = document.RootElement.GetRawText(); var row = JsonNode.Parse(bytes)!.AsObject();
            var name = row["name"]?.GetValue<string>() ?? throw Invalid();
            return (source, row, name);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { throw Invalid(); }
    }
    private static string Anchor(string story, string field, bool start)
    {
        if (story.Contains("{{" + field + "}}", StringComparison.Ordinal)) return story;
        var insertion = "{{#if " + field + "}}{{" + field + "}}\n{{/if}}";
        var first = story.IndexOf("{{", StringComparison.Ordinal); if (first < 0) first = 0;
        var last = story.LastIndexOf("}}", StringComparison.Ordinal); last = last < 0 ? story.Length : last + 2;
        var trim = story.LastIndexOf("{{trim}}", StringComparison.Ordinal); if (trim < 0) trim = story.Length;
        return story.Insert(start ? first : Math.Min(last, trim), insertion);
    }
    public static byte[] Write(TavernContextPreset preset, CancellationToken token = default)
    {
        TavernTemplateSettingsService.Validate(new() { ContextPresets = [preset] }, token);
        var typed = JsonSerializer.SerializeToNode(preset.Definition, Portable)!.AsObject();
        typed["story_string_role"] = preset.Definition.StoryStringRole switch { "system" => 0, "user" => 1, "assistant" => 2, _ => throw Invalid() };
        return Write(preset.Name, preset.Source, typed, false, token);
    }
    public static byte[] Write(TavernInstructPreset preset, CancellationToken token = default)
    {
        TavernTemplateSettingsService.Validate(new() { InstructPresets = [preset] }, token);
        return Write(preset.Name, preset.Source, JsonSerializer.SerializeToNode(preset.Definition, Portable)!.AsObject(), true, token);
    }
    public static byte[] Write(TavernSystemPromptPreset preset, CancellationToken token = default)
    {
        TavernTemplateSettingsService.Validate(new() { SystemPromptPresets = [preset] }, token);
        return Write(preset.Name, preset.Source, JsonSerializer.SerializeToNode(preset.Definition, Portable)!.AsObject(), false, token);
    }
    private static byte[] Write(string name, string? source, JsonObject typed, bool instruct, CancellationToken token)
    {
        var row = source is { } original ? JsonNode.Parse(original)!.AsObject() : new JsonObject();
        foreach (var property in typed) row[property.Key] = property.Value?.DeepClone();
        row["name"] = name;
        if (instruct)
            foreach (var obsolete in new[] { "separator_sequence", "names", "names_force_groups", "system_sequence_prefix", "system_sequence_suffix" }) row.Remove(obsolete);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(row);
        if (bytes.Length > MaximumBytes) throw Limit();
        using var check = JsonDocument.Parse(bytes, new() { MaxDepth = 32 }); ValidateSource(check.RootElement.GetRawText(), token);
        return bytes;
    }
    public static void ValidateSource(string? source, CancellationToken token = default)
        => _ = Guard(() => { ValidateSourceCore(source, token); return true; });

    private static void ValidateSourceCore(string? source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is null) return;
        if (Encoding.UTF8.GetByteCount(source) > MaximumBytes) throw Limit();
        using var document = JsonDocument.Parse(source, new() { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
        var nodes = 0; Walk(document.RootElement, 0);
        void Walk(JsonElement value, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (++nodes > 10000 || depth > 32) throw Limit();
            if (value.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                { Text(property.Name); if (!names.Add(property.Name)) throw Invalid(); Walk(property.Value, depth + 1); }
            }
            else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) Walk(item, depth + 1);
            else if (value.ValueKind == JsonValueKind.String) Text(value.GetString()!);
        }
        static void Text(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\0') throw Invalid();
                if (!char.IsSurrogate(text[i])) continue;
                if (!char.IsHighSurrogate(text[i]) || ++i >= text.Length || !char.IsLowSurrogate(text[i])) throw Invalid();
            }
        }
    }
    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException) { throw Invalid(); }
    }
    private static ArgumentException Invalid() => new("TAVERN_TEMPLATE_INVALID");
    private static ArgumentException Limit() => new("TAVERN_TEMPLATE_LIMIT");
}
