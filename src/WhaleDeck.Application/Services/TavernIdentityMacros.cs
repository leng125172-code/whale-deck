using System.Text;

namespace WhaleDeck.Application.Services;

// Deterministic identity/card and persisted-history macros. Unknown/dynamic macros remain intact.
// The ordered passes follow the pinned default (non-experimental) upstream environment.
public sealed partial class TavernIdentityMacros
{
    public const string Profile = "identity-history-text-time-choice-v1";
    private const int MaximumReplacements = 4096;
    private const long MaximumWorkBytes = 128 * 1024 * 1024;
    private static readonly string[] LegacyIdentityNames = ["<USER>", "<BOT>", "<CHAR>"];
    private readonly (string Key, string Value)[] legacy;
    private readonly (string Key, string Value)[] fields;
    private readonly (string Key, string Value)[] history;
    private readonly CancellationToken token;
    private readonly string choiceSeed;
    private readonly ITavernTimeFormatter? time;
    private readonly TavernIdleTimeSnapshot? idleTime;
    private long work;
    private int replacements;
    public bool UsedRandomChoice { get; private set; }
    public bool UsedTimeMacro { get; private set; }

    public TavernIdentityMacros(TavernContextSource source, TavernPersona? persona, CancellationToken token, Action? check = null,
        ITavernTimeFormatter? time = null)
    {
        this.token = token;
        this.time = time;
        idleTime = source.IdleTime;
        choiceSeed = source.ChoiceSeed ?? TavernChoiceMacros.ResolveSeed(source.Conversation.Id, null, token);
        token.ThrowIfCancellationRequested(); check?.Invoke();
        var role = source.Character;
        var user = persona?.Name ?? "我";
        // Card fields are resolved by the upstream's base identity pass before entering the environment.
        string Field(string? text) => Names(Trim(text ?? "")).Replace("\r", "", StringComparison.Ordinal);
        string Names(string text)
        {
            foreach (var (key, value) in new[] { ("<USER>", user), ("<BOT>", role.Name), ("<CHAR>", role.Name),
                ("{{user}}", user), ("{{char}}", role.Name) }) text = Replace(text, key, value, check);
            return text;
        }
        var prompts = source.Prompts ?? TavernPrompts.Empty;
        legacy = [("<USER>", user), ("<BOT>", role.Name), ("<CHAR>", role.Name)];
        fields = [
            ("{{charPrompt}}", prompts.Draft.PreferCharacterMain ? Field(role.SystemPrompt) : ""),
            ("{{charInstruction}}", prompts.Draft.PreferCharacterPostHistory ? Field(role.PostHistoryInstructions) : ""),
            ("{{charJailbreak}}", prompts.Draft.PreferCharacterPostHistory ? Field(role.PostHistoryInstructions) : ""),
            ("{{description}}", Field(role.Description)), ("{{personality}}", Field(role.Personality)),
            ("{{scenario}}", Field(role.Scenario)), ("{{persona}}", Field(persona?.Description)),
            ("{{mesExamplesRaw}}", Field(role.Examples)), ("{{charVersion}}", role.CardVersion ?? ""),
            ("{{char_version}}", role.CardVersion ?? ""), ("{{charDepthPrompt}}", Field(role.DepthPrompt)),
            ("{{creatorNotes}}", Field(role.CreatorNotes)), ("{{user}}", user), ("{{char}}", role.Name)
        ];
        history = source.HistoryMacros is { } snapshot ? TavernHistoryMacros.Fields(snapshot).ToArray() : [];
    }

    public string Expand(string text, Action? check = null, int maximumBytes = TavernContext.MaximumBytes,
        Func<string, string>? transform = null)
    {
        token.ThrowIfCancellationRequested();
        check?.Invoke();
        var rawContent = text;
        if (Encoding.UTF8.GetByteCount(text) > maximumBytes) throw Limit();
        if (!text.Contains("{{", StringComparison.Ordinal) && !text.Contains('<', StringComparison.Ordinal)) return text;
        foreach (var (key, value) in legacy) text = Replace(text, key, transform?.Invoke(value) ?? value, check, maximumBytes);
        text = Replace(text, "{{newline}}", transform?.Invoke("\n") ?? "\n", check, maximumBytes);
        text = ReplaceText(text, TrimMatches(text), check, maximumBytes, transform);
        text = Replace(text, "{{noop}}", transform?.Invoke("") ?? "", check, maximumBytes);
        foreach (var (key, value) in fields) text = Replace(text, key, transform?.Invoke(value) ?? value, check, maximumBytes);
        // Upstream history macros run after the environment. Text inserted here
        // must not run the identity pass again or become a recursive program.
        foreach (var (key, value) in history) text = Replace(text, key, transform?.Invoke(value) ?? value, check, maximumBytes);
        text = ReplaceText(text, ReverseMatches(text, check), check, maximumBytes, transform);
        text = ReplaceText(text, CommentMatches(text), check, maximumBytes, transform);
        text = ReplaceTime(text, check, maximumBytes, transform);
        text = ReplaceText(text, ChoiceMatches(text, false, 0, check), check, maximumBytes, transform);
        if (Find(text, "{{pick", 0) >= 0)
            text = ReplaceText(text, ChoiceMatches(text, true, TavernChoiceMacros.Hash(rawContent, token), check), check, maximumBytes, transform);
        return text;
    }

    public static bool HasUnresolved(string text) => text.Contains("{{", StringComparison.Ordinal) ||
        LegacyIdentityNames.Any(key => text.Contains(key, StringComparison.OrdinalIgnoreCase));

    private string Replace(string text, string key, string value, Action? check, int maximumBytes = TavernContext.MaximumBytes)
    {
        var first = Find(text, key, 0);
        if (first < 0) return text;
        var inputBytes = Encoding.UTF8.GetByteCount(text);
        var valueBytes = Encoding.UTF8.GetByteCount(value);
        work = checked(work + inputBytes);
        if (work > MaximumWorkBytes || inputBytes > maximumBytes) throw Limit();
        var result = new StringBuilder(Math.Min(text.Length, TavernContext.MaximumBytes));
        var offset = 0; var outputBytes = inputBytes;
        for (var index = first; index >= 0; index = Find(text, key, offset))
        {
            token.ThrowIfCancellationRequested(); check?.Invoke();
            if (++replacements > MaximumReplacements) throw Limit();
            outputBytes = checked(outputBytes - key.Length + valueBytes);
            work = checked(work + valueBytes);
            if (outputBytes > maximumBytes || work > MaximumWorkBytes) throw Limit();
            result.Append(text, offset, index - offset); result.Append(value);
            offset = index + key.Length;
        }
        result.Append(text, offset, text.Length - offset);
        return result.ToString();
    }

    private static int Find(string text, string key, int start)
    {
        for (var index = text.IndexOf(key[0], start); index >= 0 && index <= text.Length - key.Length;
            index = text.IndexOf(key[0], index + 1))
        {
            var match = true;
            for (var position = 0; position < key.Length; position++)
            {
                var actual = text[index + position]; var expected = key[position];
                if (actual is >= 'A' and <= 'Z') actual = (char)(actual + ('a' - 'A'));
                if (expected is >= 'A' and <= 'Z') expected = (char)(expected + ('a' - 'A'));
                if (actual != expected) { match = false; break; }
            }
            if (match) return index;
        }
        return -1;
    }

    private static string Trim(string text)
    {
        static bool White(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
            >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
        var first = 0; var last = text.Length;
        while (first < last && White(text[first])) first++;
        while (last > first && White(text[last - 1])) last--;
        return text[first..last];
    }

    private static ArgumentException Limit() => new("TAVERN_MACRO_LIMIT");
}
