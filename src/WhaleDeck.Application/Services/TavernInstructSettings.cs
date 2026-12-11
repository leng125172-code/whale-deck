using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public sealed record TavernInstructSettings
{
    public bool Enabled { get; init; }
    public bool Wrap { get; init; } = true;
    public bool Macro { get; init; } = true;
    public string NamesBehavior { get; init; } = "force";
    public bool SystemSameAsUser { get; init; }
    public bool SkipExamples { get; init; }
    public bool SequencesAsStopStrings { get; init; } = true;
    public string InputSequence { get; init; } = "";
    public string OutputSequence { get; init; } = "";
    public string InputSuffix { get; init; } = "";
    public string OutputSuffix { get; init; } = "";
    public string SystemSequence { get; init; } = "";
    public string SystemSuffix { get; init; } = "";
    public string FirstInputSequence { get; init; } = "";
    public string LastInputSequence { get; init; } = "";
    public string FirstOutputSequence { get; init; } = "";
    public string LastOutputSequence { get; init; } = "";
    public string LastSystemSequence { get; init; } = "";
    public string StoryStringPrefix { get; init; } = "";
    public string StoryStringSuffix { get; init; } = "";
    public string StopSequence { get; init; } = "";
    public string UserAlignmentMessage { get; init; } = "";
}

public sealed record TavernInstructContext(string ChatStart = "", string ExampleSeparator = "", bool UseStopStrings = true,
    int StoryStringPosition = 0);
public sealed record TavernInstructNames(string User, string Character, bool IsGroup = false, string[]? GroupNames = null);

// One formatter belongs to one authorized composition attempt. It performs no I/O or state writes.
public sealed partial class TavernInstructFormatter
{
    public const int MaximumSettingsBytes = 128 * 1024;
    public const int MaximumFieldBytes = 64 * 1024;
    public const int MaximumOutputBytes = TavernContext.MaximumBytes;
    public const int MaximumWorkBytes = 128 * 1024 * 1024;
    private readonly TavernInstructSettings settings;
    private readonly TavernInstructContext context;
    private readonly TavernInstructNames names;
    private readonly Func<string, string> substitute;
    private readonly CancellationToken token;
    private readonly long started = System.Diagnostics.Stopwatch.GetTimestamp();
    private long workBytes;

    public TavernInstructFormatter(TavernInstructSettings settings, TavernInstructContext context,
        TavernInstructNames names, Func<string, string> substitute, CancellationToken token = default)
    {
        this.token = token; Check();
        if (settings is null || context is null || names is null || substitute is null) throw Invalid();
        this.settings = settings; this.context = context; this.substitute = substitute;
        if (settings.NamesBehavior is not ("none" or "force" or "always") || context.StoryStringPosition is < -1 or > 2 ||
            names.GroupNames is { Length: > 256 }) throw Invalid();
        this.names = names with { GroupNames = names.GroupNames?.ToArray() ?? [] };
        foreach (var value in new[] { settings.InputSequence, settings.OutputSequence, settings.InputSuffix, settings.OutputSuffix,
            settings.SystemSequence, settings.SystemSuffix, settings.FirstInputSequence, settings.LastInputSequence,
            settings.FirstOutputSequence, settings.LastOutputSequence, settings.LastSystemSequence, settings.StoryStringPrefix,
            settings.StoryStringSuffix, settings.StopSequence, settings.UserAlignmentMessage, context.ChatStart, context.ExampleSeparator })
            Charge(value, MaximumFieldBytes);
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(settings)) + Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(context)) > MaximumSettingsBytes)
            throw Limit();
        Charge(names.User, 4096); Charge(names.Character, 4096);
        foreach (var name in this.names.GroupNames!) Charge(name, 4096);
    }

    private void Check()
    {
        token.ThrowIfCancellationRequested();
        if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(2)) throw Limit();
    }

    private void Charge(string text, int maximum = MaximumOutputBytes)
    {
        Check();
        if (text is null) throw Invalid();
        if (text.Length > maximum) throw Limit();
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) Check();
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) throw Invalid();
        }
        var bytes = Encoding.UTF8.GetByteCount(text);
        workBytes = checked(workBytes + bytes);
        if (bytes > maximum || workBytes > MaximumWorkBytes) throw Limit();
    }

    private string Bound(string text) { Charge(text); return text; }
    private string Join(IEnumerable<string> parts, string separator = "")
    {
        var array = parts.ToArray(); long bytes = 0;
        foreach (var part in array) { Charge(part); bytes += Encoding.UTF8.GetByteCount(part); }
        bytes += (long)Math.Max(0, array.Length - 1) * Encoding.UTF8.GetByteCount(separator);
        if (bytes > MaximumOutputBytes) throw Limit();
        return Bound(string.Join(separator, array));
    }
    private void Retain(List<string> result, string text, ref long bytes)
    {
        Check(); var added = Encoding.UTF8.GetByteCount(text);
        if (bytes + added > MaximumOutputBytes) throw Limit();
        bytes += added; result.Add(text);
    }
    private string Expand(string text)
    {
        Charge(text); var result = substitute(text); Check();
        return result is null ? throw Invalid() : Bound(result);
    }
    private static string Or(string preferred, string fallback) => preferred.Length > 0 ? preferred : fallback;
    private static bool WhiteSpace(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
        >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
    private static string TrimEnd(string value)
    {
        var end = value.Length; while (end > 0 && WhiteSpace(value[end - 1])) end--; return value[..end];
    }
    private static ArgumentException Invalid() => new("TAVERN_INSTRUCT_INVALID");
    private static ArgumentException Limit() => new("TAVERN_INSTRUCT_LIMIT");
}
