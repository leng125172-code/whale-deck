using System.Text;

namespace WhaleDeck.Application.Services;

public sealed partial class TavernInstructFormatter
{
    public string FormatSystem(string? systemPrompt) => Bound(systemPrompt ?? "");

    public string FormatChat(string name, string message, bool isUser, bool isNarrator = false,
        bool forceAvatar = false, int forceSequence = 0)
    {
        Charge(name, 4096); Charge(message);
        if (forceSequence is < 0 or > 2) throw Invalid();
        var includeNames = !isNarrator && (settings.NamesBehavior == "always" ||
            settings.NamesBehavior == "force" && (names.IsGroup || forceAvatar) && name != names.User);
        var prefix = isNarrator ? (settings.SystemSameAsUser ? settings.InputSequence : settings.SystemSequence) :
            isUser ? forceSequence switch
            {
                1 => Or(settings.FirstInputSequence, settings.InputSequence),
                2 => Or(settings.LastInputSequence, settings.InputSequence),
                _ => settings.InputSequence
            } : forceSequence switch
            {
                1 => Or(settings.FirstOutputSequence, settings.OutputSequence),
                2 => Or(settings.LastOutputSequence, settings.OutputSequence),
                _ => settings.OutputSequence
            };
        var suffix = isNarrator ? (settings.SystemSameAsUser ? settings.InputSuffix : settings.SystemSuffix) :
            isUser ? settings.InputSuffix : settings.OutputSuffix;
        if (settings.Macro)
        {
            prefix = Replace(Expand(prefix), "{{name}}", Or(name, "System"), true, true);
            suffix = Replace(Expand(suffix), "{{name}}", Or(name, "System"), true, true);
        }
        if (suffix.Length == 0 && settings.Wrap) suffix = "\n";
        var body = includeNames && name.Length > 0 ? Join([name, ": ", message, suffix]) : Join([message, suffix]);
        return Join(new[] { prefix, body }.Where(value => value.Length > 0), settings.Wrap ? "\n" : "");
    }

    public string FormatStory(string story)
    {
        Charge(story);
        if (story.Length == 0 || context.StoryStringPosition == 1) return story;
        if (settings.StoryStringPrefix.Length > 0)
        {
            // The reference expands story sequences even when the instruct macro switch is off.
            var prefix = Replace(Expand(settings.StoryStringPrefix), "{{name}}", "System", true, true);
            story = Join([prefix, settings.Wrap ? "\n" : "", story]);
        }
        if (settings.StoryStringSuffix.Length > 0) story = Join([story, Expand(settings.StoryStringSuffix)]);
        return story;
    }

    public string FormatPrompt(string name, bool isImpersonate = false, string promptBias = "", bool isQuiet = false,
        bool isQuietToLoud = false)
    {
        Charge(name, 4096); Charge(promptBias);
        var includeNames = name.Length > 0 && (settings.NamesBehavior == "always" || names.IsGroup && settings.NamesBehavior == "force") &&
            !(isQuiet && !isQuietToLoud);
        var sequence = isImpersonate ? Or(settings.LastInputSequence, settings.InputSequence) :
            isQuiet && !isQuietToLoud ? Or(settings.LastSystemSequence, settings.OutputSequence) :
            Or(settings.LastOutputSequence, settings.OutputSequence);
        var filler = includeNames && settings.LastOutputSequence.Length > 0 && settings.OutputSequence.Length > 0 &&
            sequence == settings.LastOutputSequence && WhiteSpace(settings.OutputSequence[^1]) && !WhiteSpace(settings.LastOutputSequence[^1])
            ? settings.OutputSequence[^1..] : "";
        if (settings.Macro) sequence = Replace(Expand(sequence), "{{name}}", Or(name, "System"), true, true);
        var separator = settings.Wrap ? "\n" : "";
        var text = includeNames ? Join([separator, sequence, separator, filler, name, ":"]) : Join([separator, sequence]);
        if (isQuiet && separator.Length > 0) text = text[separator.Length..];
        if (!isImpersonate && promptBias.Length > 0)
            text = Join([text, includeNames ? promptBias : Join([separator, TavernWorldPlacement.TrimStart(promptBias)])]);
        return Bound((settings.Wrap ? TrimEnd(text) : text) + (includeNames ? "" : separator));
    }

    public string[] GetStoppingSequences(bool isPreset = false, bool? useStopStrings = null)
    {
        Check(); var result = new List<string>(); long retained = 0;
        if (isPreset || settings.Enabled)
        {
            var sequences = new List<string> { settings.StopSequence };
            if (settings.SequencesAsStopStrings)
                sequences.AddRange([
                    Replace(settings.InputSequence, "{{name}}", names.User, true, true),
                    Replace(settings.OutputSequence, "{{name}}", names.Character, true, true),
                    Replace(settings.FirstOutputSequence, "{{name}}", names.Character, true, true),
                    Replace(settings.LastOutputSequence, "{{name}}", names.Character, true, true),
                    Replace(settings.SystemSequence, "{{name}}", "System", true, true),
                    Replace(settings.LastSystemSequence, "{{name}}", "System", true, true)]);
            foreach (var value in Join(sequences, "\n").Split('\n').Distinct(StringComparer.Ordinal))
            {
                Check();
                if (TavernWorldKeywordScan.Trim(value).Length == 0) continue;
                var wrapped = settings.Wrap ? Join(["\n", value]) : value;
                // Deduplication occurs before expansion; resulting collisions are deliberately retained.
                Retain(result, settings.Macro ? Expand(wrapped) : wrapped, ref retained);
            }
        }
        if (useStopStrings ?? context.UseStopStrings)
        {
            if (context.ChatStart.Length > 0) Retain(result, Join(["\n", Expand(context.ChatStart)]), ref retained);
            if (context.ExampleSeparator.Length > 0) Retain(result, Join(["\n", Expand(context.ExampleSeparator)]), ref retained);
        }
        _ = Join(result); return result.ToArray();
    }

    private int Find(string source, string find, int offset, bool ignoreCase)
    {
        if (!ignoreCase) return source.IndexOf(find, offset, StringComparison.Ordinal);
        // These fixed ASCII tokens use ECMAScript /i without /u; long-s must not match S.
        for (var i = offset; i <= source.Length - find.Length; i++)
        {
            if ((i & 4095) == 0) Check();
            var matches = true;
            for (var j = 0; j < find.Length; j++)
            {
                var a = source[i + j]; var b = find[j];
                if (a is >= 'A' and <= 'Z') a = (char)(a + 32);
                if (b is >= 'A' and <= 'Z') b = (char)(b + 32);
                if (a != b) { matches = false; break; }
            }
            if (matches) return i;
        }
        return -1;
    }

    // JavaScript replacement strings interpret $$, $&, $` and $' even for {{name}}.
    // Preserve that behavior without executing a regex or evaluating replacement text as code.
    private string Replace(string source, string find, string replacement, bool ignoreCase, bool all)
    {
        Charge(source); Charge(replacement);
        var index = Find(source, find, 0, ignoreCase);
        if (index < 0) return source;
        var output = new StringBuilder(); long bytes = 0; var offset = 0;
        while (index >= 0)
        {
            Check(); Append(source.AsSpan(offset, index - offset));
            for (var start = 0; start < replacement.Length;)
            {
                var dollar = replacement.IndexOf('$', start);
                if (dollar < 0 || dollar + 1 == replacement.Length) { Append(replacement.AsSpan(start)); break; }
                Append(replacement.AsSpan(start, dollar - start));
                switch (replacement[dollar + 1])
                {
                    case '$': Append("$"); break;
                    case '&': Append(source.AsSpan(index, find.Length)); break;
                    case '`': Append(source.AsSpan(0, index)); break;
                    case '\'': Append(source.AsSpan(index + find.Length)); break;
                    default: Append("$"); start = dollar + 1; continue;
                }
                start = dollar + 2;
            }
            offset = index + find.Length;
            if (!all) break;
            index = Find(source, find, offset, ignoreCase);
        }
        Append(source.AsSpan(offset)); return Bound(output.ToString());

        void Append(ReadOnlySpan<char> value)
        {
            Check(); var added = Encoding.UTF8.GetByteCount(value);
            if (bytes + added > MaximumOutputBytes || workBytes + added > MaximumWorkBytes) throw Limit();
            bytes += added; workBytes += added;
            // Check spans before allocation, including repeated original-prefix/suffix replacement tokens.
            output.Append(value);
        }
    }
}
