using System.Security.Cryptography;
using System.Text;

namespace WhaleDeck.Application.Services;

public sealed partial class TavernIdentityMacros
{
    private IEnumerable<TextReplacement> ChoiceMatches(string text, bool stable, long rawHash, Action? check)
    {
        var prefix = stable ? "{{pick" : "{{random";
        var offset = 0;
        for (var index = Find(text, prefix, offset); index >= 0; index = Find(text, prefix, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            var argument = index + prefix.Length;
            if (argument < text.Length && JsWhite(text[argument])) argument++;
            if (argument >= text.Length || text[argument] != ':') { offset = index + prefix.Length; continue; }
            argument++;
            if (argument < text.Length && text[argument] == ':' && argument + 1 < text.Length && text[argument + 1] != '}') argument++;
            var end = text.IndexOf('}', argument);
            if (end < 0) yield break;
            if (end == argument || end + 1 >= text.Length || text[end + 1] != '}') { offset = end + 1; continue; }
            var list = text[argument..end];
            work = checked(work + Encoding.UTF8.GetByteCount(list) + (stable ? Encoding.UTF8.GetByteCount(choiceSeed) : 0));
            if (work > MaximumWorkBytes) throw Limit();
            // Upstream tests the complete argument for :: before considering comma escapes.
            // Its placeholder replacement also deliberately affects literal placeholder text.
            var colons = list.Contains("::", StringComparison.Ordinal);
            if (!colons) list = list.Replace("\\,", "##�COMMA�##", StringComparison.Ordinal);
            work = checked(work + Encoding.UTF8.GetByteCount(list));
            if (work > MaximumWorkBytes) throw Limit();
            var separator = colons ? "::" : ",";
            var count = 1; var position = 0;
            for (var next = list.IndexOf(separator, position, StringComparison.Ordinal); next >= 0;
                next = list.IndexOf(separator, position, StringComparison.Ordinal))
            {
                if ((count & 1023) == 0) { token.ThrowIfCancellationRequested(); check?.Invoke(); }
                count++; position = next + separator.Length;
            }
            var selected = stable ? TavernChoiceMacros.Pick(choiceSeed, rawHash, index, count, token) : RandomNumberGenerator.GetInt32(count);
            if (!stable) UsedRandomChoice = true;
            position = 0;
            for (var item = 0; item < selected; item++)
            {
                if ((item & 1023) == 0) token.ThrowIfCancellationRequested();
                position = list.IndexOf(separator, position, StringComparison.Ordinal) + separator.Length;
            }
            var finish = list.IndexOf(separator, position, StringComparison.Ordinal);
            var value = list[position..(finish < 0 ? list.Length : finish)];
            if (!colons) value = Trim(value).Replace("##�COMMA�##", ",", StringComparison.Ordinal);
            yield return new(index, end + 2 - index, value); offset = end + 2;
        }
    }

    private static bool JsWhite(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
        >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
}
