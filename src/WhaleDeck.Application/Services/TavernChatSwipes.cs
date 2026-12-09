using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public sealed record TavernMessageSwipes(int Count, int Selected);

public static class TavernChatSwipes
{
    public const int MaximumCandidates = 1000;
    private static readonly string[] InfoFields = ["send_date", "gen_started", "gen_finished", "extra"];

    public static string? GreetingSource(string greeting, string[] alternatives, string name, DateTimeOffset created)
    {
        if (alternatives.Length == 0) return null;
        var swipes = new JsonArray(new[] { greeting }.Concat(alternatives)
            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        var source = new JsonObject { ["swipes"] = swipes, ["swipe_id"] = 0 };
        return TavernChatJsonl.Message(source.ToJsonString(), "character", name, greeting, false, created);
    }

    public static TavernMessageSwipes? Describe(string? source, string speaker, string text)
    {
        var state = Read(source, speaker, text);
        return state is null ? null : new(state.Value.Texts.Count, state.Value.Selected);
    }

    public static (string Text, string Source) Select(string? source, string speaker, string text, int index)
    {
        var state = Read(source, speaker, text) ?? throw Invalid();
        var (message, texts, selected) = state;
        if (index < 0 || index >= texts.Count) throw Invalid();
        var info = message["swipe_info"] as JsonArray;
        if (info is null)
        {
            // An unsupported metadata shape must survive export; do not overwrite it to enable switching.
            if (message["swipe_info"] is not null) throw Invalid();
            message["swipe_info"] = info = new JsonArray();
        }
        while (info.Count < texts.Count) info.Add(null);
        var currentInfo = info[selected] as JsonObject;
        if (info[selected] is not null && currentInfo is null) throw Invalid();
        currentInfo ??= new JsonObject();
        foreach (var field in InfoFields)
        {
            if (message[field] is { } value) currentInfo[field] = value.DeepClone();
            else currentInfo.Remove(field);
        }
        info[selected] = currentInfo.DeepClone();
        if (info[index] is not null && info[index] is not JsonObject) throw Invalid();
        var targetInfo = info[index] as JsonObject;
        foreach (var field in InfoFields)
        {
            if (targetInfo?[field] is { } value) message[field] = value.DeepClone();
            else message.Remove(field);
        }
        message["mes"] = texts[index];
        message["swipes"] = new JsonArray(texts.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        message["swipe_id"] = index;
        return (texts[index], message.ToJsonString());
    }

    public static string? Edit(string? source, string speaker, string oldText, string text)
    {
        var state = Read(source, speaker, oldText);
        if (state is null) return source;
        var (message, texts, selected) = state.Value;
        texts[selected] = text;
        message["mes"] = text;
        message["swipes"] = new JsonArray(texts.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        message["swipe_id"] = selected;
        return message.ToJsonString();
    }

    private static (JsonObject Message, List<string> Texts, int Selected)? Read(string? source, string speaker, string text)
    {
        if (source is null || speaker != "character") return null;
        try
        {
            var message = JsonNode.Parse(source, documentOptions: new() { MaxDepth = 32 }) as JsonObject;
            if (message?["swipes"] is not JsonArray swipes || swipes.Count is < 1 or > MaximumCandidates)
                return null;
            if (message["swipe_info"] is { } information && information is not JsonArray) return null;
            var texts = new List<string>();
            foreach (var swipe in swipes)
            {
                if (swipe is not JsonValue item || !item.TryGetValue<string>(out var candidate) ||
                    candidate.Length > TavernConversations.MessageLimit ||
                    candidate.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                    return null;
                texts.Add(candidate);
            }
            var selected = message["swipe_id"] is JsonValue id && id.TryGetValue<int>(out var index) &&
                index >= 0 && index < texts.Count ? index : texts.FindIndex(candidate => candidate == text);
            if (selected < 0 || texts[selected] != text)
            {
                // Earlier exports may contain an edited main text with stale swipe data.
                // Preserve both by treating the current text as an additional candidate.
                if (texts.Count == MaximumCandidates) return null;
                selected = texts.Count;
                texts.Add(text);
            }
            if (message["swipe_info"] is JsonArray details &&
                details.Take(texts.Count).Any(value => value is not null &&
                    (value is not JsonObject candidateInfo || candidateInfo["extra"] is not (null or JsonObject))))
                return null;
            return (message, texts, selected);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Opaque, unsupported imported metadata remains exportable without activating it.
            return null;
        }
    }

    private static ArgumentException Invalid() => new("TAVERN_CHAT_SWIPE_INVALID");
}
