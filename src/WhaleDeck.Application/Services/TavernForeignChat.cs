using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public static class TavernForeignChat
{
    public static async Task<TavernChatArchive> ReadAsync(Stream content, string format, int? historyIndex,
        DateTimeOffset now, CancellationToken token)
    {
        if (format is not ("ooba" or "agnai" or "risu" or "kobold" or "cai") ||
            (format != "cai" && historyIndex.HasValue) || historyIndex < 0)
            throw Invalid();
        var bytes = await TavernChatJsonl.ReadBytesAsync(content, token);
        try
        {
            var json = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
            var root = Object(JsonNode.Parse(json, documentOptions: new() { MaxDepth = 32 }));
            var metadata = root.DeepClone().AsObject();
            JsonObject? selection = null;
            var messages = new List<JsonObject>();
            var userName = "我";
            var characterName = "角色";
            switch (format)
            {
                case "ooba":
                    metadata.Remove("data_visible");
                    // The hidden prompt transcript is retained as source metadata, never executed.
                    foreach (var turn in Array(root["data_visible"]))
                    {
                        var pair = Array(turn);
                        if (pair.Count != 2) throw Invalid();
                        for (var index = 0; index < 2; index++)
                        {
                            if (pair[index] is null) continue;
                            var text = Text(pair[index]);
                            if (text.Length != 0) Add(index == 0, text, new JsonObject { ["cell"] = index });
                        }
                    }
                    break;
                case "agnai":
                    metadata.Remove("messages");
                    foreach (var item in Array(root["messages"]))
                    {
                        var message = Object(item);
                        var user = message["userId"] is { } value && Text(value).Length != 0;
                        Add(user, Text(message["msg"]), message);
                    }
                    break;
                case "risu":
                    if (Text(root["type"]) != "risuChat") throw Invalid();
                    var data = Object(root["data"]);
                    Object(metadata["data"]).Remove("message");
                    foreach (var item in Array(data["message"]))
                    {
                        var message = Object(item);
                        var role = Text(message["role"]);
                        if (role is not ("user" or "char" or "assistant")) throw Invalid();
                        var date = now;
                        if (message["time"] is { } time)
                        {
                            var raw = time is JsonValue numeric && numeric.TryGetValue<long>(out var number)
                                ? number : long.Parse(Text(time), CultureInfo.InvariantCulture);
                            date = DateTimeOffset.FromUnixTimeMilliseconds(raw);
                        }
                        Add(role == "user", message["data"] is null ? "" : Text(message["data"]), message, date,
                            message["name"] is null ? null : Text(message["name"]));
                    }
                    break;
                case "kobold":
                    var settings = Object(root["savedsettings"]);
                    userName = settings["chatname"] is null ? userName : Text(settings["chatname"]);
                    characterName = settings["chatopponent"] is null ? characterName :
                        Text(settings["chatopponent"]).Split("||$||", StringSplitOptions.None)[0];
                    metadata.Remove("actions");
                    metadata.Remove("prompt");
                    if (root["prompt"] is { } prompt && Text(prompt).Length != 0) AddKobold(Text(prompt));
                    foreach (var action in Array(root["actions"])) AddKobold(Text(action));
                    break;
                case "cai":
                    var histories = Array(Object(root["histories"])["histories"]);
                    if (histories.Count == 0 || histories.Count > TavernChatJsonl.MaximumMessages) throw Invalid();
                    if (historyIndex is null && histories.Count != 1)
                        throw new ArgumentException("TAVERN_CHAT_HISTORY_REQUIRED");
                    var selected = historyIndex ?? 0;
                    if (selected >= histories.Count) throw Invalid();
                    var history = Object(histories[selected]);
                    Object(metadata["histories"]).Remove("histories");
                    var historyMetadata = history.DeepClone().AsObject();
                    historyMetadata.Remove("msgs");
                    selection = new JsonObject
                    {
                        ["metadata"] = historyMetadata,
                        ["history_index"] = selected,
                        ["history_count"] = histories.Count
                    };
                    foreach (var item in Array(history["msgs"]))
                    {
                        var message = Object(item);
                        var user = Object(message["src"])["is_human"]?.GetValue<bool>() ?? throw Invalid();
                        Add(user, Text(message["text"]), message);
                    }
                    break;
            }
            var header = new JsonObject
            {
                ["user_name"] = userName,
                ["character_name"] = characterName,
                ["create_date"] = now.ToString("O", CultureInfo.InvariantCulture),
                ["chat_metadata"] = new JsonObject
                {
                    ["whaledeck_source"] = new JsonObject
                    {
                        ["format"] = format, ["metadata"] = metadata, ["selection"] = selection
                    }
                }
            };
            using var normalized = new MemoryStream();
            WriteLine(header);
            foreach (var message in messages) WriteLine(message);
            var archive = TavernChatJsonl.Read(normalized.ToArray(), now, token);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(Encoding.UTF8.GetBytes($"WhaleDeck.ForeignChat.v1\n{format}\n{historyIndex?.ToString(CultureInfo.InvariantCulture) ?? "default"}\n"));
            digest.AppendData(bytes);
            return archive with { Digest = Convert.ToHexString(digest.GetHashAndReset()) };

            void WriteLine(JsonObject value)
            {
                var line = Encoding.UTF8.GetBytes(value.ToJsonString() + "\n");
                if (normalized.Length + line.Length > TavernChatJsonl.MaximumBytes)
                    throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
                normalized.Write(line);
            }

            void AddKobold(string text) => Add(text.Contains("{{[INPUT]}}", StringComparison.Ordinal),
                text.Replace("{{[INPUT]}}", "", StringComparison.Ordinal)
                    .Replace("{{[OUTPUT]}}", "", StringComparison.Ordinal).Trim(),
                new JsonObject { ["text"] = text });

            void Add(bool user, string text, JsonObject source, DateTimeOffset? date = null, string? name = null)
            {
                token.ThrowIfCancellationRequested();
                if (messages.Count >= TavernChatJsonl.MaximumMessages)
                    throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
                messages.Add(new JsonObject
                {
                    ["is_user"] = user,
                    ["name"] = name ?? (user ? userName : characterName),
                    ["mes"] = text,
                    ["send_date"] = (date ?? now).ToString("O", CultureInfo.InvariantCulture),
                    ["extra"] = new JsonObject { ["whaledeck_source"] = source.DeepClone() }
                });
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or
            DecoderFallbackException or OverflowException or ArgumentOutOfRangeException)
        {
            throw Invalid();
        }
    }

    private static JsonObject Object(JsonNode? value) => value as JsonObject ?? throw Invalid();
    private static JsonArray Array(JsonNode? value) => value as JsonArray ?? throw Invalid();
    private static string Text(JsonNode? value) => value?.GetValue<string>() ?? throw Invalid();
    private static ArgumentException Invalid() => new("TAVERN_CHAT_ARCHIVE_INVALID");
}
