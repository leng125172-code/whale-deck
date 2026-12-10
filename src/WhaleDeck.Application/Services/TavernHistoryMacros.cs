using System.Globalization;
using System.Text;

namespace WhaleDeck.Application.Services;

public sealed record TavernHistoryMacroMessage(string Speaker, string Text, bool IsSystem = false,
    int? SwipeCount = null, int? SwipeIndex = null, bool SwipeNull = false, bool SwipeUnsupported = false);
public sealed record TavernHistoryMacroSnapshot(int Count, int? LastMessageId, string LastMessage,
    string LastUserMessage, string LastCharMessage, int? LastSwipeId, string? CurrentSwipeId, bool Complete = true);

public static class TavernHistoryMacros
{
    // The full persisted, non-deleted chat, including explicitly excluded messages.
    // Exclusion affects prompt history; an explicit history macro still refers to the chat.
    public static TavernHistoryMacroSnapshot Read(IReadOnlyList<TavernHistoryMacroMessage> messages, CancellationToken token)
    {
        if (messages.Count > TavernContext.MaximumMessages) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        int? last = null; string? user = null, character = null; var bytes = 0; var complete = true;
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            token.ThrowIfCancellationRequested();
            var row = messages[index];
            complete &= !row.SwipeUnsupported;
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(row.Text));
            if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            // Persisted canonical swipes are finished. Legacy rows can contain the
            // upstream's in-progress index; do not expose their unfinished text.
            if (row.SwipeCount is { } count && (row.SwipeIndex ?? (row.SwipeNull ? 0 : -1)) >= count) continue;
            last ??= index;
            if (!row.IsSystem)
            {
                if (row.Speaker == "user") user ??= row.Text;
                else character ??= row.Text;
            }
        }
        var tail = messages.Count == 0 ? null : messages[^1];
        var current = tail?.SwipeUnsupported == true ? null : tail?.SwipeNull == true ? ""
            : tail?.SwipeIndex is { } selected ? ((long)selected + 1).ToString(CultureInfo.InvariantCulture) : "NaN";
        return new(messages.Count, last, last is { } id ? messages[id].Text : "", user ?? "", character ?? "",
            tail?.SwipeCount, current, complete);
    }

    public static IEnumerable<(string Key, string Value)> Fields(TavernHistoryMacroSnapshot snapshot)
    {
        if (!snapshot.Complete) yield break;
        yield return ("{{lastMessage}}", snapshot.LastMessage);
        yield return ("{{lastMessageId}}", snapshot.LastMessageId?.ToString(CultureInfo.InvariantCulture) ?? "");
        yield return ("{{lastUserMessage}}", snapshot.LastUserMessage);
        yield return ("{{lastCharMessage}}", snapshot.LastCharMessage);
        yield return ("{{lastSwipeId}}", snapshot.LastSwipeId?.ToString(CultureInfo.InvariantCulture) ?? "");
        // Unsupported opaque metadata stays unresolved instead of inventing an active value.
        if (snapshot.CurrentSwipeId is { } current) yield return ("{{currentSwipeId}}", current);
        yield return ("{{allChatRange}}", snapshot.Count == 0 ? "" : "0-" + (snapshot.Count - 1).ToString(CultureInfo.InvariantCulture));
    }
}
