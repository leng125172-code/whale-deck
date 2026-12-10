using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public sealed record TavernArchiveMessage(string Speaker, string Text, bool Excluded, DateTimeOffset CreatedAtUtc, string SourceJson);
public sealed record TavernChatArchive(string Title, DateTimeOffset CreatedAtUtc, string HeaderJson,
    TavernArchiveMessage[] Messages, string Digest);

public static class TavernChatJsonl
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    public const int MaximumMessages = 10000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 32 };

    public static async Task<TavernChatArchive> ReadAsync(Stream content, DateTimeOffset now, CancellationToken token)
        => Read(await ReadBytesAsync(content, token), now, token);

    internal static async Task<byte[]> ReadBytesAsync(Stream content, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await content.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + count > MaximumBytes) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    internal static TavernChatArchive Read(byte[] bytes, DateTimeOffset now, CancellationToken token)
    {
        if (bytes.Length > MaximumBytes) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
        try
        {
            var lines = Utf8.GetString(bytes).TrimStart('\uFEFF').Split('\n');
            var header = ReadRecord(lines[0].TrimEnd('\r'));
            if (header["chat_metadata"] is not JsonObject) throw Invalid();
            var metadata = (JsonObject)header["chat_metadata"]!;
            var title = metadata["whaledeck"]?["title"]?.GetValue<string>() ?? "导入的聊天";
            if (string.IsNullOrWhiteSpace(title) || title.Length > TavernConversations.TitleLimit || title.Any(char.IsControl))
                throw Invalid();
            var created = Date(header["create_date"], now);
            var messages = new List<TavernArchiveMessage>();
            foreach (var line in lines.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (messages.Count >= MaximumMessages) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
                var message = ReadRecord(line.TrimEnd('\r'));
                var text = message["mes"]?.GetValue<string>() ?? throw Invalid();
                if (text.Length > TavernConversations.MessageLimit ||
                    text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    throw Invalid();
                var speaker = message["is_user"]?.GetValue<bool>() ?? throw Invalid();
                var excluded = message["extra"]?["isSmallSys"]?.GetValue<bool>() ?? false;
                messages.Add(new(speaker ? "user" : "character", text, excluded,
                    Date(message["send_date"], created), message.ToJsonString()));
            }
            return new(title, created, header.ToJsonString(), messages.ToArray(), Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or DecoderFallbackException)
        {
            throw Invalid();
        }
    }

    private static JsonObject ReadRecord(string json)
    {
        using var doc = JsonDocument.Parse(json, Options);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
        return JsonNode.Parse(doc.RootElement.GetRawText())!.AsObject();
    }

    public static string Header(TavernConversation conversation, string? source, Guid[]? worldBookIds = null, long? choiceSeed = null)
    {
        var header = source is null ? new JsonObject() : ReadRecord(source);
        header["user_name"] ??= "我";
        header["character_name"] ??= conversation.CharacterName;
        header["create_date"] ??= conversation.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture);
        var metadata = header["chat_metadata"] as JsonObject ?? new();
        header["chat_metadata"] = metadata.DeepClone();
        if (choiceSeed is not null && (metadata["chat_id_hash"] is not { } cached ||
            !TavernChoiceMacros.Truthy(JsonSerializer.SerializeToElement(cached))))
            ((JsonObject)header["chat_metadata"]!)["chat_id_hash"] = choiceSeed;
        var local = metadata["whaledeck"] as JsonObject;
        var details = local?.DeepClone().AsObject() ?? new JsonObject();
        details["format_version"] = 1;
        details["title"] = conversation.Title;
        if (conversation.PersonaId is { } persona) details["persona_id"] = persona.ToString("D");
        else details.Remove("persona_id");
        details["worldbook_ids"] = JsonSerializer.SerializeToNode(worldBookIds ?? []);
        if (conversation.Origin is { } origin)
            details["origin"] = JsonSerializer.SerializeToNode(origin);
        ((JsonObject)header["chat_metadata"]!)["whaledeck"] = details;
        return header.ToJsonString();
    }

    public static string Message(string? source, string speaker, string name, string text, bool excluded,
        DateTimeOffset created, TavernPersonaIdentity? identity = null)
    {
        var message = source is null ? new JsonObject() : ReadRecord(source);
        if (identity is not null) message["name"] = identity.Name;
        else message["name"] ??= name;
        message["is_user"] = speaker == "user";
        message["mes"] = text;
        message["send_date"] ??= created.ToString("O", CultureInfo.InvariantCulture);
        var extra = message["extra"] as JsonObject ?? new();
        message["extra"] = extra.DeepClone();
        ((JsonObject)message["extra"]!)["isSmallSys"] = excluded;
        return message.ToJsonString();
    }

    public static Guid? StoredPersonaId(string source)
    {
        var value = ReadRecord(source)["chat_metadata"]?["whaledeck"]?["persona_id"];
        return value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && id != Guid.Empty
            ? id : null;
    }

    public static Guid[] StoredWorldBookIds(string source)
    {
        var value = ReadRecord(source)["chat_metadata"]?["whaledeck"]?["worldbook_ids"];
        if (value is null) return [];
        if (value is not JsonArray { Count: <= 1 } ids) throw Invalid();
        return ids.Select(item => item is JsonValue scalar && scalar.TryGetValue<string>(out var text) &&
            Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty ? id : throw Invalid()).ToArray();
    }

    public static TavernPersonaIdentity? ReadIdentity(string? source)
    {
        if (source is null) return null;
        var name = ReadRecord(source)["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        return DisplayName(name) is { } valid ? new(null, valid) : null;
    }

    public static string? DisplayName(string? name) =>
        name is { Length: > 0 and <= 120 } && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl) ? name : null;

    private static DateTimeOffset Date(JsonNode? value, DateTimeOffset fallback) =>
        value is JsonValue date && date.TryGetValue<string>(out var text) &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime().AddTicks(-(parsed.Ticks % TimeSpan.TicksPerMicrosecond)) : fallback;

    private static ArgumentException Invalid() => new("TAVERN_CHAT_ARCHIVE_INVALID");
}
