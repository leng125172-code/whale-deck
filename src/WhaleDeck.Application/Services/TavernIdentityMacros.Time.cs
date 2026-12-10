namespace WhaleDeck.Application.Services;

public sealed partial class TavernIdentityMacros
{
    private static readonly (string Key, string Format)[] TimeFields = [
        ("{{time}}", "LT"), ("{{date}}", "LL"), ("{{weekday}}", "dddd"),
        ("{{isotime}}", "HH:mm"), ("{{isodate}}", "YYYY-MM-DD")
    ];

    // The caller owns one frozen formatter for its entire operation. Never
    // create a clock per field, callback, keyword, regex or recursive pass.
    private string ReplaceTime(string text, Action? check, int maximumBytes, Func<string, string>? transform)
    {
        if (time is null) return text;
        foreach (var (key, format) in TimeFields)
            if (Find(text, key, 0) >= 0)
            {
                BeforeTime(check);
                var value = time.Format(format);
                text = Replace(text, key, transform?.Invoke(value) ?? value, check, maximumBytes);
            }
        text = ReplaceText(text, DateTimeMatches(text, check), check, maximumBytes, transform);
        if (idleTime is not null && Find(text, "{{idle_duration}}", 0) >= 0)
        {
            BeforeTime(check);
            if (TavernIdleTimeMacro.Resolve(idleTime, time, token) is { } value)
                text = Replace(text, "{{idle_duration}}", transform?.Invoke(value) ?? value, check, maximumBytes);
        }
        text = ReplaceText(text, OffsetMatches(text, check), check, maximumBytes, transform);
        return ReplaceText(text, DifferenceMatches(text, check), check, maximumBytes, transform);
    }

    private void BeforeTime(Action? check)
    {
        token.ThrowIfCancellationRequested(); check?.Invoke();
        if (replacements >= MaximumReplacements) throw Limit();
        UsedTimeMacro = true;
    }

    private IEnumerable<TextReplacement> DateTimeMatches(string text, Action? check)
    {
        const string prefix = "{{datetimeformat";
        var offset = 0; var brace = -1;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            var start = index + prefix.Length;
            offset = start;
            // The pinned expression requires literal ASCII spaces, not \s.
            if (start >= text.Length || text[start] != ' ') continue;
            while (start < text.Length && text[start] == ' ')
            { if ((start & 1023) == 0) { token.ThrowIfCancellationRequested(); check?.Invoke(); } start++; }
            if (brace < start) brace = text.IndexOf('}', start);
            if (brace < 0) yield break;
            if (brace + 1 >= text.Length || text[brace + 1] != '}') continue;
            BeforeTime(check);
            yield return new(index, brace + 2 - index, time!.Format(text[start..brace]));
            offset = brace + 2;
        }
    }

    private IEnumerable<TextReplacement> OffsetMatches(string text, Action? check)
    {
        const string prefix = "{{time_UTC";
        var offset = 0;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            var start = index + prefix.Length; offset = start;
            if (start >= text.Length || text[start] is not ('+' or '-')) continue;
            var end = start + 1;
            while (end < text.Length && char.IsAsciiDigit(text[end]))
            { if ((end & 1023) == 0) { token.ThrowIfCancellationRequested(); check?.Invoke(); } end++; }
            if (end == start + 1 || end + 1 >= text.Length || text[end] != '}' || text[end + 1] != '}') continue;
            BeforeTime(check);
            yield return new(index, end + 2 - index, time!.FormatUtcOffset(text[start..end]));
            offset = end + 2;
        }
    }

    private IEnumerable<TextReplacement> DifferenceMatches(string text, Action? check)
    {
        const string prefix = "{{timeDiff::";
        var offset = 0; var lineEnd = -1;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            var start = index + prefix.Length;
            if (index >= lineEnd)
            {
                var newline = text.AsSpan(start).IndexOfAny("\r\n\u2028\u2029");
                lineEnd = newline < 0 ? text.Length : start + newline;
            }
            var separator = text.IndexOf("::", start, lineEnd - start, StringComparison.Ordinal);
            var end = separator < 0 ? -1 : text.IndexOf("}}", separator + 2, lineEnd - separator - 2, StringComparison.Ordinal);
            if (end < 0) { offset = Math.Min(text.Length, lineEnd + 1); continue; }
            BeforeTime(check);
            yield return new(index, end + 2 - index, time!.Difference(text[start..separator], text[(separator + 2)..end]));
            offset = end + 2;
        }
    }
}
