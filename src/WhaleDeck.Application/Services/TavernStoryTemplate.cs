using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public interface ITavernStorySyntaxParser
{
    JsonDocument Parse(string sourceText, CancellationToken token);
}

public sealed record TavernStoryFields(string Description = "", string Personality = "", string Persona = "", string Scenario = "",
    string System = "", string Character = "", string User = "", string WorldBefore = "", string WorldAfter = "",
    string AnchorBefore = "", string AnchorAfter = "", string Examples = "", string RawExamples = "");
public sealed record TavernStoryRenderResult(string Content, string[] MissingFields);
public sealed record TavernTextStoryResult(string Content, string PostHistory, string[] MissingFields);

// The canonical dependency parses syntax only. All data lookup, helper behavior,
// macro calls, partial scopes and rendering execute here in C# against plain values.
public sealed class TavernStoryTemplate(ITavernStorySyntaxParser parser)
{
    public const int MaximumTemplateBytes = 64 * 1024;
    public const int MaximumAstBytes = 8 * 1024 * 1024;
    public const int MaximumOutputBytes = TavernContext.MaximumBytes;
    public const int MaximumWorkBytes = 128 * 1024 * 1024;
    public const int MaximumSteps = 250000;
    public const int MaximumDepth = 64;
    public const string DefaultTemplate = "{{#if system}}{{system}}\n{{/if}}{{#if description}}{{description}}\n{{/if}}{{#if personality}}{{char}}'s personality: {{personality}}\n{{/if}}{{#if scenario}}Scenario: {{scenario}}\n{{/if}}{{#if persona}}{{persona}}\n{{/if}}";

    public TavernTextStoryResult RenderText(TavernTemplateDraft templates, TavernPromptDraft prompts,
        TavernContextCharacter character, TavernStoryFields fields, Func<string, string> baseReplace,
        Func<string, string, string> substitute, Func<string, string> expand, CancellationToken token = default)
    {
        var budget = new TavernStoryBudget(token);
        TavernTemplateSettingsService.Validate(templates, token);
        if (prompts is null || character is null || fields is null) throw Invalid();
        var system = TavernSystemPromptRules.PrepareText(templates.SystemPrompt, templates.SystemPromptEnabled,
            templates.Instruct.Enabled, prompts.PreferCharacterMain, prompts.PreferCharacterPostHistory,
            character.SystemPrompt ?? "", character.PostHistoryInstructions ?? "", baseReplace, substitute, token);
        budget.Check();
        var story = Render(templates.Context.StoryString, fields with { System = system.Main }, templates.Instruct,
            templates.Context.StoryStringPosition, expand, token);
        budget.Check();
        if ((long)Encoding.UTF8.GetByteCount(story.Content) + Encoding.UTF8.GetByteCount(system.PostHistory) > MaximumOutputBytes)
            throw Limit();
        return new(story.Content, system.PostHistory, story.MissingFields);
    }

    public TavernStoryRenderResult Render(string template, TavernStoryFields fields, TavernInstructSettings instruct,
        int storyPosition, Func<string, string> expand, CancellationToken token = default)
    {
        var budget = new TavernStoryBudget(token);
        if (fields is null || instruct is null || expand is null || storyPosition is < -1 or > 2) throw Invalid();
        budget.Text(template, MaximumTemplateBytes);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["description"] = fields.Description, ["personality"] = fields.Personality, ["persona"] = fields.Persona,
            ["scenario"] = fields.Scenario, ["system"] = fields.System, ["char"] = fields.Character, ["user"] = fields.User,
            ["wiBefore"] = fields.WorldBefore, ["wiAfter"] = fields.WorldAfter,
            ["loreBefore"] = fields.WorldBefore, ["loreAfter"] = fields.WorldAfter,
            ["anchorBefore"] = fields.AnchorBefore, ["anchorAfter"] = fields.AnchorAfter,
            ["mesExamples"] = fields.Examples, ["mesExamplesRaw"] = fields.RawExamples
        };
        long input = 0;
        foreach (var (key, value) in data)
        {
            if (key is "loreBefore" or "loreAfter") continue;
            budget.Text((string)value!); input += Encoding.UTF8.GetByteCount((string)value!);
        }
        if (input > MaximumOutputBytes) throw Limit();
        using var ast = parser.Parse(template, token);
        budget.Check();
        var interpreter = new TavernStoryInterpreter(budget, expand);
        var content = interpreter.Render(ast.RootElement, data);
        // The reference expands missing helpers during rendering, then performs
        // one final macro pass over the complete rendered text.
        content = interpreter.Expand(content);
        var start = 0; while (start < content.Length && content[start] == '\n') start++;
        content = content[start..];
        if (content.Length > 0 && !content.EndsWith('\n') && storyPosition != 1 &&
            (!instruct.Enabled || instruct.Wrap && instruct.StoryStringSuffix.Length == 0))
        {
            if (Encoding.UTF8.GetByteCount(content) >= MaximumOutputBytes) throw Limit();
            content += "\n";
        }
        budget.Check();
        var missing = new List<string>();
        foreach (var (name, legacy) in WarningFields)
            if (((string)data[name]!).Length > 0 && !template.Contains("{{" + name + "}}", StringComparison.Ordinal) &&
                (legacy is null || !template.Contains("{{" + legacy + "}}", StringComparison.Ordinal))) missing.Add(name);
        return new(content, missing.ToArray());
    }

    private static readonly (string Name, string? Legacy)[] WarningFields =
        [("description", null), ("personality", null), ("persona", null), ("scenario", null), ("wiBefore", "loreBefore"), ("wiAfter", "loreAfter")];
    internal static ArgumentException Invalid() => new("TAVERN_STORY_INVALID");
    internal static ArgumentException Limit() => new("TAVERN_STORY_LIMIT");
}

internal sealed class TavernStoryBudget(CancellationToken token)
{
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly long allocated = GC.GetAllocatedBytesForCurrentThread();
    private long work;
    private int steps;
    internal void Check(int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        if (GC.GetAllocatedBytesForCurrentThread() - allocated > TavernStoryTemplate.MaximumWorkBytes ||
            ++steps > TavernStoryTemplate.MaximumSteps || depth > TavernStoryTemplate.MaximumDepth ||
            Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(2)) throw TavernStoryTemplate.Limit();
    }
    internal void Text(string value, int maximum = TavernStoryTemplate.MaximumOutputBytes)
    {
        Check(); if (value is null) throw TavernStoryTemplate.Invalid();
        if (value.Length > maximum) throw TavernStoryTemplate.Limit();
        for (var i = 0; i < value.Length; i++)
        {
            if ((i & 4095) == 0) Check();
            if (!char.IsSurrogate(value[i])) continue;
            if (!char.IsHighSurrogate(value[i]) || i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) throw TavernStoryTemplate.Invalid();
        }
        Charge(value.AsSpan(), maximum);
    }
    internal int Charge(ReadOnlySpan<char> text, int maximum = TavernStoryTemplate.MaximumOutputBytes)
    {
        Check(); var bytes = Encoding.UTF8.GetByteCount(text);
        work += bytes;
        if (bytes > maximum || work > TavernStoryTemplate.MaximumWorkBytes) throw TavernStoryTemplate.Limit();
        return bytes;
    }
}

internal interface ITavernStoryOutput { void Write(string value); }
internal sealed class TavernStoryOutput(TavernStoryBudget budget) : ITavernStoryOutput
{
    private readonly StringBuilder text = new();
    private long bytes;
    private bool pendingHigh;
    public void Write(string value)
    {
        _ = budget.Charge(value.AsSpan()); var added = 0; var pending = pendingHigh;
        for (var i = 0; i < value.Length; i++)
        {
            if ((i & 4095) == 0) budget.Check();
            var c = value[i];
            if (pending)
            {
                if (!char.IsLowSurrogate(c)) throw TavernStoryTemplate.Invalid();
                added += 4; pending = false; continue;
            }
            if (char.IsHighSurrogate(c)) pending = true;
            else if (char.IsLowSurrogate(c)) throw TavernStoryTemplate.Invalid();
            else added += c <= 0x7f ? 1 : c <= 0x7ff ? 2 : 3;
        }
        if (bytes + added > TavernStoryTemplate.MaximumOutputBytes) throw TavernStoryTemplate.Limit();
        bytes += added; pendingHigh = pending; text.Append(value);
    }
    internal string Result()
    {
        budget.Check(); if (pendingHigh) throw TavernStoryTemplate.Invalid(); return text.ToString();
    }
}
internal sealed class TavernStoryIndentedOutput(ITavernStoryOutput output, string indent) : ITavernStoryOutput
{
    private bool lineStart = true;
    public void Write(string value)
    {
        var start = 0;
        while (start < value.Length)
        {
            if (lineStart) output.Write(indent);
            var newline = value.IndexOf('\n', start);
            if (newline < 0) { output.Write(value[start..]); lineStart = false; break; }
            output.Write(value[start..(newline + 1)]); lineStart = true; start = newline + 1;
        }
    }
}
