using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WhaleDeck.Application.Services;

public sealed record TavernRegexScript(string Id, string ScriptName, string FindRegex, string ReplaceString,
    string[] TrimStrings, int[] Placement, bool Disabled = false, bool MarkdownOnly = false, bool PromptOnly = false,
    bool RunOnEdit = false, int SubstituteRegex = 0, int? MinDepth = null, int? MaxDepth = null, JsonElement? Source = null);
public sealed record TavernRegexRules(TavernRegexScript[] Global, TavernRegexScript[] Preset, TavernRegexScript[] Character,
    bool PresetAllowed = false, bool CharacterAllowed = false, bool Disabled = false);
public sealed record TavernRegexContext(int Placement, bool IsMarkdown = false, bool IsPrompt = false,
    bool IsEdit = false, int? Depth = null);
public sealed record TavernRegexMatch(int Index, int Length, string?[] Captures, IReadOnlyDictionary<string, string?> Named);
public sealed record TavernRegexDecision(string Scope, string Id, string Status, int Matches = 0);
public sealed record TavernRegexResult(string Text, TavernRegexDecision[] Decisions);

public interface ITavernRegexRuntime : IDisposable
{
    // null denotes an invalid ECMAScript expression, not a timeout or an empty match list.
    TavernRegexMatch[]? Matches(string expression, string text);
}
public interface ITavernRegexRuntimeFactory
{
    ITavernRegexRuntime Create(CancellationToken token);
}

// Attempt-local C# rule orchestration. The caller supplies its authorized snapshot and macro
// environment. Neither imported rules nor replacement text execute host code.
public static partial class TavernRegex
{
    public const int MaximumTextBytes = 1024 * 1024;
    public const int MaximumRules = 128;
    private const int MaximumConfigurationBytes = 3 * MaximumTextBytes;
    public const int MaximumMatches = 4096;
    private const long MaximumWorkBytes = 64 * 1024 * 1024;

    public static TavernRegexResult Apply(TavernRegexRules rules, string text, TavernRegexContext context,
        ITavernRegexRuntime runtime, Func<string, bool, string> substitute, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew(); long work = 0; var matchesUsed = 0;
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(2)) throw Limit();
        }
        void Charge(string value)
        {
            Check(); var size = Encoding.UTF8.GetByteCount(value); work = checked(work + size);
            if (size > MaximumTextBytes || work > MaximumWorkBytes) throw Limit();
        }
        string Substitute(string value, bool escaped = false)
        {
            Charge(value); var result = substitute(value, escaped) ?? throw Invalid(); Charge(result); return result;
        }
        Check(); Validate(rules);
        if (!ValidPlacement(context.Placement) || context.Depth is < 0 or > 10000) throw Invalid();
        Charge(text);
        var decisions = new List<TavernRegexDecision>();
        var ordered = new[] { (Scope: "global", Scripts: rules.Global, Allowed: true),
            (Scope: "preset", Scripts: rules.Preset, Allowed: rules.PresetAllowed),
            (Scope: "character", Scripts: rules.Character, Allowed: rules.CharacterAllowed) };
        foreach (var (scope, scripts, allowed) in ordered)
            foreach (var script in scripts)
            {
                Check();
                var status = rules.Disabled ? "extension-disabled" : !allowed ? "scope-not-allowed" : script.Disabled ? "disabled" :
                    !((script.MarkdownOnly && context.IsMarkdown) || (script.PromptOnly && context.IsPrompt) ||
                      (!script.MarkdownOnly && !script.PromptOnly && !context.IsMarkdown && !context.IsPrompt)) ? "mode-filtered" :
                    context.IsEdit && !script.RunOnEdit ? "edit-filtered" :
                    context.Depth is { } depth && (script.MinDepth is >= -1 && depth < script.MinDepth ||
                        script.MaxDepth is >= 0 && depth > script.MaxDepth) ? "depth-filtered" :
                    !script.Placement.Contains(context.Placement) ? "placement-filtered" :
                    text.Length == 0 || script.FindRegex.Length == 0 ? "empty-input-or-pattern" : null;
                if (status is not null) { decisions.Add(new(scope, script.Id, status)); continue; }
                var pattern = script.SubstituteRegex == 0 ? script.FindRegex : Substitute(script.FindRegex, script.SubstituteRegex == 2);
                Charge(pattern); Charge(text);
                var found = runtime.Matches(pattern, text); Check();
                if (found is null) { decisions.Add(new(scope, script.Id, "invalid-pattern")); continue; }
                matchesUsed = checked(matchesUsed + found.Length);
                if (matchesUsed > MaximumMatches) throw Limit();
                var template = MatchMacro().Replace(script.ReplaceString, "$$0");
                var output = new StringBuilder(); var offset = 0; long outputBytes = 0;
                void Append(string value)
                {
                    Charge(value); outputBytes = checked(outputBytes + Encoding.UTF8.GetByteCount(value));
                    if (outputBytes > MaximumTextBytes) throw Limit(); output.Append(value);
                }
                foreach (var match in found)
                {
                    Check();
                    if (match.Index < offset || match.Length < 0 || match.Index > text.Length - match.Length || match.Captures.Length == 0)
                        throw Invalid();
                    Append(text[offset..match.Index]);
                    var replacement = CaptureReference().Replace(template, reference =>
                    {
                        Check(); string? value;
                        if (reference.Groups[1].Success)
                        {
                            if (!int.TryParse(reference.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return "";
                            // The fixed source exposes replace callback offset/input arguments for out-of-range
                            // $N. Those are not capture groups. Reject instead of leaking input or throwing a JS TypeError.
                            if (number >= match.Captures.Length)
                            {
                                if (number <= match.Captures.Length + 1 || number == match.Captures.Length + 2 && match.Named.Count > 0)
                                    throw new ArgumentException("TAVERN_REGEX_CAPTURE_INVALID");
                                return "";
                            }
                            value = match.Captures[number];
                        }
                        else value = match.Named.GetValueOrDefault(reference.Groups[2].Value);
                        if (string.IsNullOrEmpty(value)) return "";
                        Charge(value);
                        foreach (var trim in script.TrimStrings)
                        {
                            var part = Substitute(trim);
                            if (part.Length > 0) value = value.Replace(part, "", StringComparison.Ordinal);
                            Charge(value);
                        }
                        return value;
                    });
                    Append(Substitute(replacement)); offset = match.Index + match.Length;
                }
                Append(text[offset..]); text = output.ToString();
                decisions.Add(new(scope, script.Id, "applied", found.Length));
            }
        Check(); return new(text, decisions.ToArray());
    }

    public static void Validate(TavernRegexRules rules)
    {
        if (rules.Global is null || rules.Preset is null || rules.Character is null ||
            (long)rules.Global.Length + rules.Preset.Length + rules.Character.Length > MaximumRules) throw Invalid();
        long bytes = 0;
        foreach (var scripts in new[] { rules.Global, rules.Preset, rules.Character })
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var script in scripts)
            {
                if (script is null || string.IsNullOrWhiteSpace(script.Id) || script.Id.Length > 128 || !ids.Add(script.Id) ||
                    string.IsNullOrWhiteSpace(script.ScriptName) || script.ScriptName.Length > 120 ||
                    script.FindRegex is null || script.ReplaceString is null || script.TrimStrings is not { Length: <= 64 } ||
                    script.TrimStrings.Any(value => value is null) || script.Placement is not { Length: > 0 and <= 7 } ||
                    script.Placement.Distinct().Count() != script.Placement.Length || script.Placement.Any(value => value is < 0 or > 6) ||
                    script.SubstituteRegex is < 0 or > 2 || script.MinDepth is < -1 or > 10000 || script.MaxDepth is < -1 or > 10000) throw Invalid();
                foreach (var value in new[] { script.Id, script.ScriptName, script.FindRegex, script.ReplaceString }.Concat(script.TrimStrings))
                {
                    var size = Encoding.UTF8.GetByteCount(value);
                    bytes = checked(bytes + size);
                    if (size > MaximumTextBytes || bytes > MaximumConfigurationBytes) throw Limit();
                }
            }
        }
    }

    // Escapes macro VALUES, never the whole expression; delimiters and explicit regex syntax remain intact.
    public static string EscapeMacro(string value)
    {
        var output = new StringBuilder();
        foreach (var c in value)
            output.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\v' => "\\v",
                '\f' => "\\f",
                '\0' => "\\0",
                '.' or '^' or '$' or '*' or '+' or '?' or '{' or '}' or '[' or ']' or '\\' or '/' or '|' or '(' or ')' => "\\" + c,
                _ => c.ToString()
            });
        return output.ToString();
    }

    [GeneratedRegex("{{match}}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MatchMacro();
    [GeneratedRegex(@"\$([0-9]+)|\$<([^>]+)>", RegexOptions.CultureInvariant)]
    private static partial Regex CaptureReference();
    private static bool ValidPlacement(int value) => value is 0 or 1 or 2 or 3 or 5 or 6;
    private static ArgumentException Invalid() => new("TAVERN_REGEX_INVALID");
    private static ArgumentException Limit() => new("TAVERN_REGEX_LIMIT");
}
