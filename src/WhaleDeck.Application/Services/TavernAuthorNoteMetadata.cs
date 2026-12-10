using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static class TavernAuthorNoteMetadata
{
    private static readonly JsonDocumentOptions Document = new() { MaxDepth = 32 };
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 32 };

    public static TavernAuthorNoteDraft Read(string? header, TavernAuthorNoteDraft? defaults = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var fallback = defaults ?? new();
        TavernAuthorNoteRules.Validate(fallback);
        var root = Parse(header);
        var result = ReadCore(Metadata(root), fallback);
        token.ThrowIfCancellationRequested();
        return result;
    }

    public static string FreezeDefaults(string? header, TavernAuthorNoteDraft defaults, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        TavernAuthorNoteRules.Validate(defaults);
        var root = Parse(header);
        var resolved = ReadCore(Metadata(root), defaults);
        return WriteCore(root, resolved, token);
    }

    public static string Write(string? header, TavernAuthorNoteDraft draft, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        TavernAuthorNoteRules.Validate(draft);
        return WriteCore(Parse(header), draft, token);
    }

    private static TavernAuthorNoteDraft ReadCore(JsonObject? metadata, TavernAuthorNoteDraft fallback)
    {
        var content = metadata?["note_prompt"];
        var text = content is null ? null : content is JsonValue scalar && scalar.TryGetValue<string>(out var value) ? value : throw Invalid();
        var result = TavernAuthorNoteRules.ApplyDefaults(fallback, new(text,
            Number("note_interval"), Number("note_position"), Number("note_depth"), Number("note_role")));
        return result;

        int? Number(string key) => metadata?[key] is not { } node ? null :
            node is JsonValue number && number.TryGetValue<int>(out var value) ? value : throw Invalid();
    }

    private static string WriteCore(JsonObject root, TavernAuthorNoteDraft draft, CancellationToken token)
    {
        var metadata = Metadata(root);
        if (metadata is null) root["chat_metadata"] = metadata = new();
        metadata["note_prompt"] = draft.Content;
        metadata["note_interval"] = draft.Interval;
        metadata["note_position"] = draft.Position;
        metadata["note_depth"] = draft.Depth;
        metadata["note_role"] = draft.Role;
        token.ThrowIfCancellationRequested();
        var result = root.ToJsonString(Json);
        if (Encoding.UTF8.GetByteCount(result) > TavernChatJsonl.MaximumBytes) throw Limit();
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static JsonObject Parse(string? header)
    {
        if (header is null) return new();
        if (Encoding.UTF8.GetByteCount(header) > TavernChatJsonl.MaximumBytes) throw Limit();
        try { return JsonNode.Parse(header, documentOptions: Document) is JsonObject root ? root : throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
    }

    private static JsonObject? Metadata(JsonObject root) => root["chat_metadata"] is not { } metadata ? null :
        metadata is JsonObject value ? value : throw Invalid();
    private static ArgumentException Invalid() => new("TAVERN_AUTHOR_NOTE_INVALID");
    private static ArgumentException Limit() => new("TAVERN_AUTHOR_NOTE_LIMIT");
}
