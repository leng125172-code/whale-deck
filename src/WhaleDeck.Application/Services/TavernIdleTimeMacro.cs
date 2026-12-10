using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WhaleDeck.Application.Services;

public sealed record TavernIdleTimeMessage(bool IsUser, bool IsSystem = false, string? SendDateJson = null);
public sealed record TavernIdleTimeSnapshot(Guid? MessageId, string? SendDateJson)
{
    public static readonly TavernIdleTimeSnapshot Empty = new(null, null);
}

public static partial class TavernIdleTimeMacro
{
    // JSON null produces Moment's invalid date. A missing date takes the
    // separate literal "just now" branch before normalization.
    private const string InvalidDateJson = "null";
    private const string Space = @"[\u0009-\u000D\u0020\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF]";
    private static readonly Regex[] Humanized = [HumanizedMilliseconds(), HumanizedSeconds(), HumanizedSpaced()];

    [GeneratedRegex(@"([A-Za-z0-9_]+)" + Space + @"([0-9]{1,2})," + Space + @"([0-9]{4})" + Space + @"([0-9]{1,2}):([0-9]{1,2})([aA][mM]|[pP][mM])",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript, 25)]
    private static partial Regex Meridiem();
    [GeneratedRegex(@"([0-9]{4})-([0-9]{1,2})-([0-9]{1,2})@([0-9]{1,2})h([0-9]{1,2})m([0-9]{1,2})s([0-9]{1,3})ms",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript, 25)]
    private static partial Regex HumanizedMilliseconds();
    [GeneratedRegex(@"([0-9]{4})-([0-9]{1,2})-([0-9]{1,2})@([0-9]{1,2})h([0-9]{1,2})m([0-9]{1,2})s",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript, 25)]
    private static partial Regex HumanizedSeconds();
    [GeneratedRegex(@"([0-9]{4})-([0-9]{1,2})-([0-9]{1,2}) @([0-9]{1,2})h ([0-9]{1,2})m ([0-9]{1,2})s ([0-9]{1,3})ms",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript, 25)]
    private static partial Regex HumanizedSpaced();

    // null means the pinned evaluator would leave this macro unresolved after
    // its replacement callback failed, rather than inventing a duration.
    public static string? Resolve(IReadOnlyList<TavernIdleTimeMessage> messages, ITavernTimeFormatter formatter, CancellationToken token)
    {
        if (messages.Count > TavernContext.MaximumMessages) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        var bytes = 0;
        foreach (var message in messages)
        {
            token.ThrowIfCancellationRequested();
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(message.SendDateJson ?? ""));
            if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        }
        var takeNext = false;
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            token.ThrowIfCancellationRequested();
            var message = messages[index];
            if (message.IsSystem) continue;
            if (message.IsUser && takeNext)
            {
                return ResolveDate(message.SendDateJson, formatter, token);
            }
            takeNext = true;
        }
        return "just now";
    }

    public static string? Resolve(TavernIdleTimeSnapshot snapshot, ITavernTimeFormatter formatter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Encoding.UTF8.GetByteCount(snapshot.SendDateJson ?? "") > TavernContext.MaximumBytes)
            throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        return snapshot.MessageId.HasValue ? ResolveDate(snapshot.SendDateJson, formatter, token) : "just now";
    }

    private static string? ResolveDate(string? json, ITavernTimeFormatter formatter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (json is null) return "just now";
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        if (!Truthy(value)) return "just now";
        var normalized = Normalize(value, formatter, token);
        return normalized is null ? null : formatter.HumanizeSinceValue(normalized);
    }

    private static string? Normalize(JsonElement value, ITavernTimeFormatter formatter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : null;
        // The reference's digit regexp first applies JS ToString, including
        // single-item/nested arrays; it is not a string-only check.
        var coerced = text ?? (value.ValueKind == JsonValueKind.Number ? value.GetRawText() : formatter.TryStringifyValue(value.GetRawText()));
        if (coerced is null) return null;
        if (value.ValueKind == JsonValueKind.Number || coerced is { Length: > 0 } && coerced.AsSpan().ContainsAnyExceptInRange('0', '9') is false)
        {
            var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : coerced;
            var number = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
            if (!double.IsFinite(number) || number < 0) return InvalidDateJson;
            if (number > 8640000000000000d) return null; // Date.toISOString RangeError in the reference callback.
            return JsonSerializer.Serialize(formatter.UnixMillisecondsIso(number));
        }
        var strict = formatter.IsStrictIsoValue(value.GetRawText());
        if (strict is null) return null;
        if (strict.Value) return value.GetRawText();
        if (text is null) return null; // Reference falls through to timestamp.match on this unsupported value.
        try
        {
            var match = Meridiem().Match(text);
            if (match.Success)
            {
                var groups = match.Groups;
                var month = formatter.CurrentMonthForName(groups[1].Value);
                var hour = int.Parse(groups[4].Value, CultureInfo.InvariantCulture) % 12 + (groups[6].Value[0] is 'p' or 'P' ? 12 : 0);
                return JsonSerializer.Serialize($"{groups[3].Value}-{month}-{groups[2].Value.PadLeft(2, '0')}T{hour.ToString("00", CultureInfo.InvariantCulture)}:{groups[5].Value.PadLeft(2, '0')}:00");
            }
            foreach (var pattern in Humanized)
            {
                token.ThrowIfCancellationRequested();
                match = pattern.Match(text);
                if (!match.Success) continue;
                var groups = match.Groups;
                var milliseconds = groups.Count > 7 && groups[7].Success ? "." + groups[7].Value.PadLeft(3, '0') : "";
                return JsonSerializer.Serialize($"{groups[1].Value.PadLeft(4, '0')}-{groups[2].Value.PadLeft(2, '0')}-{groups[3].Value.PadLeft(2, '0')}T{groups[4].Value.PadLeft(2, '0')}:{groups[5].Value.PadLeft(2, '0')}:{groups[6].Value.PadLeft(2, '0')}{milliseconds}Z");
            }
            return InvalidDateJson;
        }
        catch (RegexMatchTimeoutException) { throw new ArgumentException("TAVERN_TIME_LIMIT"); }
    }

    private static bool Truthy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
        JsonValueKind.String => value.GetString()!.Length != 0,
        JsonValueKind.Number => value.TryGetDouble(out var number) && number != 0 && !double.IsNaN(number),
        _ => true
    };

}
