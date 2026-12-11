namespace WhaleDeck.Application.Services;

public sealed partial class TavernInstructFormatter
{
    public string[] FormatExamples(string[] blocks)
    {
        Check();
        if (blocks is null || blocks.Length > 4096) throw Invalid();
        _ = Join(blocks);
        var heading = context.ExampleSeparator.Length > 0 ? Join([Expand(context.ExampleSeparator), "\n"]) : "";
        string[] Fallback()
        {
            var values = new List<string>(); long bytes = 0;
            foreach (var block in blocks) Retain(values, Replace(block, "<START>\n", heading, true, false), ref bytes);
            return values.ToArray();
        }
        if (settings.SkipExamples) return Fallback();
        var includeNames = settings.NamesBehavior == "always";
        var includeGroupNames = names.IsGroup && settings.NamesBehavior is "always" or "force";
        var inputPrefix = settings.InputSequence; var outputPrefix = settings.OutputSequence;
        var inputSuffix = settings.InputSuffix; var outputSuffix = settings.OutputSuffix;
        if (settings.Macro)
        {
            inputPrefix = Replace(Expand(inputPrefix), "{{name}}", names.User, true, true);
            outputPrefix = Replace(Expand(outputPrefix), "{{name}}", names.Character, true, true);
            inputSuffix = Replace(Expand(inputSuffix), "{{name}}", names.User, true, true);
            outputSuffix = Replace(Expand(outputSuffix), "{{name}}", names.Character, true, true);
            // Unlike chat formatting, examples add the default newline only with macros enabled.
            if (inputSuffix.Length == 0 && settings.Wrap) inputSuffix = "\n";
            if (outputSuffix.Length == 0 && settings.Wrap) outputSuffix = "\n";
        }
        var result = new List<string>(); long retained = 0;
        foreach (var block in blocks)
        {
            Check();
            var cleaned = Replace(block, "<START>", "{Example Dialogue:}", true, false).Replace("\r", "", StringComparison.Ordinal);
            var examples = ParseExamples(cleaned, includeGroupNames);
            if (examples.Count == 0) continue;
            if (heading.Length > 0) Retain(result, heading, ref retained);
            foreach (var example in examples)
            {
                var includeThisName = !includeGroupNames && (includeNames || settings.NamesBehavior == "force" && example.User);
                var prefix = example.User ? inputPrefix : outputPrefix;
                var suffix = example.User ? inputSuffix : outputSuffix;
                var name = example.User ? names.User : names.Character;
                var content = includeThisName ? Join([name, ": ", example.Content]) : example.Content;
                Retain(result, Join(new[] { prefix, Join([content, suffix]) }.Where(value => value.Length > 0), settings.Wrap ? "\n" : ""), ref retained);
                if (result.Count > 20000) throw Limit();
            }
        }
        if (result.Count == 0) return Fallback();
        _ = Join(result); return result.ToArray();
    }

    private List<(bool User, string Content)> ParseExamples(string text, bool appendNames)
    {
        var result = new List<(bool User, string Content)>();
        var firstNewline = text.IndexOf('\n');
        if (firstNewline < 0) return result;
        var currentStart = firstNewline + 1;
        var userTag = names.User + ":"; var characterTag = names.Character + ":";
        var groupTags = names.GroupNames!.Select(name => name + ":").ToArray();
        var inUser = false; var inBot = false; var botName = names.Character;
        // Scan line spans instead of allocating an array proportional to the number of newlines.
        for (var start = currentStart; ;)
        {
            Check(); var newline = text.IndexOf('\n', start);
            var end = newline < 0 ? text.Length : newline;
            var line = text.AsSpan(start, end - start);
            if (line.StartsWith(userTag, StringComparison.Ordinal))
            {
                inUser = true;
                if (inBot) Add(botName, false, start - 1, start);
                inBot = false;
            }
            else
            {
                var isCharacter = line.StartsWith(characterTag, StringComparison.Ordinal);
                var isBot = isCharacter;
                if (!isBot)
                    foreach (var tag in groupTags)
                        if (line.StartsWith(tag, StringComparison.Ordinal)) { isBot = true; break; }
                if (isBot)
                {
                    if (!isCharacter && groupTags.Length > 0) botName = line[..line.IndexOf(':')].ToString();
                    inBot = true;
                    if (inUser) Add(names.User, true, start - 1, start);
                    inUser = false;
                }
            }
            if (newline < 0) break;
            start = newline + 1;
        }
        if (inUser) Add(names.User, true, text.Length, text.Length);
        else if (inBot) Add(botName, false, text.Length, text.Length);
        return result;

        void Add(string name, bool user, int end, int nextStart)
        {
            var span = text.AsSpan(currentStart, end - currentStart);
            var bytes = System.Text.Encoding.UTF8.GetByteCount(span);
            if (workBytes + bytes > MaximumWorkBytes) throw Limit();
            workBytes += bytes;
            var content = span.ToString();
            var index = content.IndexOf(name + ":", StringComparison.Ordinal);
            if (index >= 0) content = content.Remove(index, name.Length + 1);
            content = TavernWorldKeywordScan.Trim(content);
            if (appendNames && names.IsGroup) content = Join([name, ": ", content]);
            result.Add((user, content)); currentStart = nextStart;
            if (result.Count > TavernContext.MaximumMessages) throw Limit();
        }
    }
}
