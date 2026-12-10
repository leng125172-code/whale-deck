using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldExamplePlacement(bool Before, string Content);
public sealed record TavernWorldDepthPlacement(int Depth, int Role, string[] Entries);
public sealed record TavernWorldPlacementDecision(TavernWorldEntryKey Key, string Status);
public sealed record TavernWorldTextTransformContext(int? Depth)
{
    public string Placement { get; } = "world-info";
    public bool IsMarkdown { get; }
    public bool IsPrompt { get; } = true;
}
public sealed record TavernWorldPlacementPlan(string Before, string After, TavernWorldExamplePlacement[] Examples,
    string[] AuthorNoteBefore, string[] AuthorNoteAfter, TavernWorldDepthPlacement[] DepthEntries,
    IReadOnlyDictionary<string, string[]> Outlets, TavernWorldPlacementDecision[] Decisions);

// Builds the actual routed text from this attempt's selected entries. The required transform
// callback belongs to the server's post-selection regex pipeline; there is no silent fallback.
public static class TavernWorldPlacement
{
    public static TavernWorldPlacementPlan Build(TavernWorldActivationResult activation,
        Func<TavernWorldSelectedEntry, TavernWorldTextTransformContext, string> transform, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token);
        var selected = activation.Selected;
        if (selected.Length > 8192) throw TavernWorldPromptBudget.Limit();
        if (selected.Select(item => Key(item.Source)).Distinct().Count() != selected.Length || selected.Any(item =>
            item.Source.Book.Id == Guid.Empty || item.Source.Book.Version < 1 || item.Source.Entry.Uid < 0 || !item.Source.Entry.Enabled ||
            item.Source.Entry.Position is < 0 or > 7 || item.Source.Entry.Depth is < 0 or > 1000 || item.Source.Entry.Role is < 0 or > 2))
            throw TavernWorldPromptBudget.Invalid();
        var before = new List<string>(); var after = new List<string>();
        var examples = new List<TavernWorldExamplePlacement>(); var noteBefore = new List<string>(); var noteAfter = new List<string>();
        var depths = new List<(int Depth, int Role, List<string> Entries)>();
        var outlets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var decisions = new List<TavernWorldPlacementDecision>(); long retained = 0;
        foreach (var item in selected.OrderByDescending(item => item.Source.Entry.Order))
        {
            budget.Check(); var entry = item.Source.Entry;
            budget.Charge(item.Content);
            var text = transform(item, new(entry.Position == 4 ? entry.Depth : null)) ?? throw TavernWorldPromptBudget.Invalid();
            budget.Charge(text);
            if (text.Length == 0) { decisions.Add(new(Key(item.Source), "empty-content")); continue; }
            string? outlet = null;
            if (entry.Position == 7)
            {
                if (entry.Source is { ValueKind: not JsonValueKind.Object }) throw TavernWorldPromptBudget.Invalid();
                if (entry.Source is { } source && source.TryGetProperty("outletName", out var value) && value.ValueKind != JsonValueKind.Null)
                {
                    if (value.ValueKind != JsonValueKind.String) throw TavernWorldPromptBudget.Invalid();
                    outlet = value.GetString();
                    if (outlet!.Length > 4096) throw TavernWorldPromptBudget.Limit();
                }
                if (string.IsNullOrEmpty(outlet)) { decisions.Add(new(Key(item.Source), "missing-outlet")); continue; }
            }
            retained = checked(retained + Encoding.UTF8.GetByteCount(text) + 1);
            if (retained > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit();
            switch (entry.Position)
            {
                case 0: before.Insert(0, text); break;
                case 1: after.Insert(0, text); break;
                case 2: noteBefore.Insert(0, text); break;
                case 3: noteAfter.Insert(0, text); break;
                case 4:
                    var index = depths.FindIndex(group => group.Depth == entry.Depth && group.Role == entry.Role);
                    if (index < 0) depths.Add((entry.Depth, entry.Role, [text]));
                    else depths[index].Entries.Insert(0, text);
                    break;
                case 5: examples.Insert(0, new(true, text)); break;
                case 6: examples.Insert(0, new(false, text)); break;
                case 7:
                    if (!outlets.TryGetValue(outlet!, out var values)) outlets.Add(outlet!, values = []);
                    values.Add(text); break;
            }
            decisions.Add(new(Key(item.Source), "placed"));
        }
        budget.Check();
        return new(budget.Join(before, "\n"), budget.Join(after, "\n"), examples.ToArray(), noteBefore.ToArray(), noteAfter.ToArray(),
            depths.Select(group => new TavernWorldDepthPlacement(group.Depth, group.Role, group.Entries.ToArray())).ToArray(),
            outlets.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.Ordinal), decisions.ToArray());
    }

    public static string ApplyAuthorNote(string original, bool shouldAddWorldInfo, TavernWorldPlacementPlan plan, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token); budget.Charge(original);
        if (!shouldAddWorldInfo) return original;
        if ((long)plan.AuthorNoteBefore.Length + plan.AuthorNoteAfter.Length > 8192) throw TavernWorldPromptBudget.Limit();
        var text = budget.Join([budget.Join(plan.AuthorNoteBefore, "\n"), original, budget.Join(plan.AuthorNoteAfter, "\n")], "\n");
        // The reference removes one leading and one trailing newline, not all whitespace.
        var start = text.StartsWith('\n') ? 1 : 0;
        var end = text.EndsWith('\n') ? text.Length - 1 : text.Length;
        return text[start..Math.Max(start, end)];
    }

    public static TavernContextItem[] InjectHistory(TavernContextItem[] history, TavernWorldPlacementPlan plan, bool isContinue,
        string userName, string characterName, Func<string, string> substitute, ITavernTextTokenizer tokenizer,
        TavernTokenizer encoding, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token);
        if (history.Length > TavernContext.MaximumMessages || plan.DepthEntries.Length > 8192) throw TavernWorldPromptBudget.Limit();
        if (plan.DepthEntries.Sum(item => (long)item.Entries.Length) > 8192) throw TavernWorldPromptBudget.Limit();
        if (!Enum.IsDefined(encoding) || plan.DepthEntries.Any(item => item.Depth is < 0 or > 1000 || item.Role is < 0 or > 2) ||
            plan.DepthEntries.Select(item => (item.Depth, item.Role)).Distinct().Count() != plan.DepthEntries.Length)
            throw TavernWorldPromptBudget.Invalid();
        long bytes = 0;
        foreach (var item in history) { budget.Charge(item.Content); bytes += Encoding.UTF8.GetByteCount(item.Content); }
        if (bytes > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit();
        var messages = history.Reverse().ToList(); var inserted = 0;
        foreach (var group in plan.DepthEntries.GroupBy(item => item.Depth).OrderBy(group => group.Key))
        {
            budget.Check(); var additions = new List<TavernContextItem>();
            foreach (var item in group.OrderBy(item => item.Role))
            {
                var text = TavernWorldKeywordScan.Trim(budget.Join(item.Entries, "\n"));
                if (text.Length > 0) { text = substitute(text) ?? throw TavernWorldPromptBudget.Invalid(); budget.Charge(text); }
                text = TrimStart(text);
                if (text.Length == 0) continue;
                bytes = checked(bytes + Encoding.UTF8.GetByteCount(text));
                if (bytes > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit();
                var tokens = tokenizer.Count(text, encoding); budget.Check();
                if (tokens < 0) throw TavernWorldPromptBudget.Invalid();
                var role = item.Role == 0 ? "system" : item.Role == 1 ? "user" : "assistant";
                additions.Add(new("world.depth", role, text, tokens, Name: item.Role == 0 ? "" : item.Role == 1 ? userName : characterName));
            }
            if (additions.Count == 0) continue;
            var depth = isContinue && group.Key == 0 ? 1 : group.Key;
            messages.InsertRange(Math.Min(depth + inserted, messages.Count), additions);
            inserted += additions.Count;
            if (messages.Count > TavernContext.MaximumMessages + 8192) throw TavernWorldPromptBudget.Limit();
        }
        messages.Reverse(); budget.Check(); return messages.ToArray();
    }

    public static string ExpandOutlets(string text, TavernWorldPlacementPlan plan, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token); budget.Charge(text);
        if (plan.Outlets.Count > 8192) throw TavernWorldPromptBudget.Limit();
        if (plan.Outlets.Sum(item => (long)item.Value.Length) > 8192) throw TavernWorldPromptBudget.Limit();
        var values = new Dictionary<string, string>(StringComparer.Ordinal); long retained = 0;
        foreach (var outlet in plan.Outlets)
        {
            budget.Check(); if (outlet.Key.Length > 4096) throw TavernWorldPromptBudget.Limit();
            var joined = budget.Join(outlet.Value, "\n"); retained += Encoding.UTF8.GetByteCount(joined);
            if (retained > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit();
            values.Add(outlet.Key, joined);
        }
        const string prefix = "{{outlet::";
        var output = new StringBuilder(); var offset = 0; var search = 0; var replacements = 0; long bytes = 0;
        void Append(string part)
        {
            budget.Charge(part); bytes = checked(bytes + Encoding.UTF8.GetByteCount(part));
            if (bytes > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit(); output.Append(part);
        }
        for (var index = FindAscii(text, prefix, search); index >= 0; index = FindAscii(text, prefix, search))
        {
            budget.Check(); budget.Charge(text.AsSpan(index));
            var first = index + prefix.Length; var end = text.IndexOf("}}", first, StringComparison.Ordinal);
            search = index + 1;
            if (end <= first || text.AsSpan(first, end - first).IndexOfAny("\n\r\u2028\u2029") >= 0) continue;
            if (++replacements > 4096) throw TavernWorldPromptBudget.Limit();
            var name = TavernWorldKeywordScan.Trim(text[first..end]);
            Append(text[offset..index]); Append(values.GetValueOrDefault(name) ?? "");
            offset = end + 2; search = offset;
        }
        Append(text[offset..]); budget.Check(); return output.ToString();
    }

    internal static int FindAscii(string text, string needle, int start)
    {
        for (var index = text.IndexOf(needle[0], start); index >= 0 && index <= text.Length - needle.Length;
            index = text.IndexOf(needle[0], index + 1))
        {
            var found = true;
            for (var offset = 0; offset < needle.Length; offset++)
            {
                var a = text[index + offset]; var b = needle[offset];
                if (a is >= 'A' and <= 'Z') a = (char)(a + 32);
                if (b is >= 'A' and <= 'Z') b = (char)(b + 32);
                if (a != b) { found = false; break; }
            }
            if (found) return index;
        }
        return -1;
    }
    internal static string TrimStart(string value)
    {
        var index = 0;
        while (index < value.Length && WhiteSpace(value[index])) index++;
        return value[index..];
    }
    private static bool WhiteSpace(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
        >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
    private static TavernWorldEntryKey Key(TavernWorldSourceEntry item) => new(item.Book.Id, item.Entry.Uid);
}

internal sealed class TavernWorldPromptBudget(CancellationToken token)
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private long work;
    internal void Check() { token.ThrowIfCancellationRequested(); if (elapsed.Elapsed > TimeSpan.FromSeconds(2)) throw Limit(); }
    internal void Charge(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Charge(value.AsSpan());
    }
    internal void Charge(ReadOnlySpan<char> value)
    {
        Check(); var bytes = Encoding.UTF8.GetByteCount(value); work = checked(work + bytes);
        if (bytes > TavernContext.MaximumBytes || work > 128 * 1024 * 1024) throw Limit();
    }
    internal string Join(IEnumerable<string> values, string separator)
    {
        var text = new StringBuilder(); long bytes = 0; var first = true;
        void Append(string value)
        {
            Charge(value); bytes = checked(bytes + Encoding.UTF8.GetByteCount(value));
            if (bytes > TavernContext.MaximumBytes) throw Limit(); text.Append(value);
        }
        foreach (var value in values) { if (!first) Append(separator); Append(value); first = false; }
        return text.ToString();
    }
    internal static ArgumentException Limit() => new("TAVERN_WORLD_PLACEMENT_LIMIT");
    internal static ArgumentException Invalid() => new("TAVERN_WORLD_PLACEMENT_INVALID");
}
