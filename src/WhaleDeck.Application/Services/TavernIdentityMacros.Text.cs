using System.Text;

namespace WhaleDeck.Application.Services;

public sealed partial class TavernIdentityMacros
{
    private readonly record struct TextReplacement(int Start, int Length, string Value);

    // These are the pinned legacy engine's ordered, non-recursive text passes.
    // All matches are over the original input of their pass, including trim's
    // adjacent CRLF/LF runs; replacement text is not rescanned by that pass.
    private string ReplaceText(string text, IEnumerable<TextReplacement> matches, Action? check, int maximumBytes,
        Func<string, string>? transform)
    {
        StringBuilder? output = null; var offset = 0; var outputBytes = 0;
        foreach (var match in matches)
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            if (output is null)
            {
                outputBytes = Encoding.UTF8.GetByteCount(text);
                work = checked(work + outputBytes);
                if (work > MaximumWorkBytes || outputBytes > maximumBytes) throw Limit();
                output = new(Math.Min(text.Length, TavernContext.MaximumBytes));
            }
            if (++replacements > MaximumReplacements) throw Limit();
            var value = transform?.Invoke(match.Value) ?? match.Value;
            var bytes = Encoding.UTF8.GetByteCount(value);
            outputBytes = checked(outputBytes - Encoding.UTF8.GetByteCount(text.AsSpan(match.Start, match.Length)) + bytes);
            work = checked(work + bytes);
            if (outputBytes > maximumBytes || work > MaximumWorkBytes) throw Limit();
            output.Append(text, offset, match.Start - offset); output.Append(value);
            offset = match.Start + match.Length;
        }
        if (output is null) return text;
        output.Append(text, offset, text.Length - offset);
        return output.ToString();
    }

    private IEnumerable<TextReplacement> TrimMatches(string text)
    {
        const string key = "{{trim}}";
        var offset = 0;
        for (var index = Find(text, key, offset); index >= 0; index = Find(text, key, offset))
        {
            token.ThrowIfCancellationRequested();
            var start = index; var end = index + key.Length;
            while (start > offset && text[start - 1] == '\n')
            { start--; if (start > offset && text[start - 1] == '\r') start--; }
            while (end < text.Length)
            {
                if (text[end] == '\n') end++;
                else if (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n') end += 2;
                else break;
            }
            yield return new(start, end - start, ""); offset = end;
        }
    }

    private IEnumerable<TextReplacement> ReverseMatches(string text, Action? check)
    {
        const string prefix = "{{reverse:";
        var offset = 0; var lineEnd = -1;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            var argument = index + prefix.Length;
            if (index >= lineEnd)
            {
                var relative = text.AsSpan(argument).IndexOfAny("\r\n\u2028\u2029");
                lineEnd = relative < 0 ? text.Length : argument + relative;
            }
            // JS .+? excludes all four line terminators and requires a character.
            // Cache each line boundary and skip a failed line to remain linear
            // even with thousands of unterminated prefixes.
            var end = argument + 1 < lineEnd ? text.IndexOf("}}", argument + 1, lineEnd - argument - 1, StringComparison.Ordinal) : -1;
            if (end < 0) { offset = Math.Min(text.Length, lineEnd + 1); continue; }
            var value = new StringBuilder(end - argument);
            for (var position = end - 1; position >= argument; position--)
            {
                if ((position & 1023) == 0) { token.ThrowIfCancellationRequested(); check?.Invoke(); }
                if (position > argument && char.IsLowSurrogate(text[position]) && char.IsHighSurrogate(text[position - 1]))
                { value.Append(text[position - 1]); value.Append(text[position]); position--; }
                else value.Append(text[position]);
            }
            yield return new(index, end + 2 - index, value.ToString()); offset = end + 2;
        }
    }

    private IEnumerable<TextReplacement> CommentMatches(string text)
    {
        const string prefix = "{{//";
        var offset = 0;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested();
            var end = text.IndexOf("}}", index + prefix.Length, StringComparison.Ordinal);
            if (end < 0) yield break;
            yield return new(index, end + 2 - index, ""); offset = end + 2;
        }
    }
}
