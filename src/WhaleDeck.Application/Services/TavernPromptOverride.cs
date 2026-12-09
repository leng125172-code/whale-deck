using System.Text;

namespace WhaleDeck.Application.Services;

public static class TavernPromptOverride
{
    public const int MaximumExpandedBytes = 128 * 1024;
    private const string Original = "{{original}}";

    public static string Resolve(bool prefer, string? template, string original, int maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!prefer || string.IsNullOrEmpty(template))
        {
            if (Encoding.UTF8.GetByteCount(original) > maximumBytes) throw new ArgumentException("TAVERN_PROMPT_OVERRIDE_LIMIT");
            return original;
        }
        Validate(template);
        var occurrences = 0;
        for (var offset = 0; ;)
        {
            token.ThrowIfCancellationRequested();
            var found = template.IndexOf(Original, offset, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            occurrences++;
            offset = found + Original.Length;
        }
        var bytes = Encoding.UTF8.GetByteCount(template) +
            (long)occurrences * (Encoding.UTF8.GetByteCount(original) - Original.Length);
        if (bytes > maximumBytes) throw new ArgumentException("TAVERN_PROMPT_OVERRIDE_LIMIT");
        // Replace once: a macro already present inside the default is literal, never evaluated recursively.
        return template.Replace(Original, original, StringComparison.OrdinalIgnoreCase);
    }

    public static void Validate(string text)
    {
        if (text.Any(value => char.IsControl(value) && value is not ('\r' or '\n' or '\t')))
            throw new ArgumentException("TAVERN_CHARACTER_TEXT_INVALID");
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]))
                throw new ArgumentException("TAVERN_CHARACTER_TEXT_INVALID");
        }
    }
}
