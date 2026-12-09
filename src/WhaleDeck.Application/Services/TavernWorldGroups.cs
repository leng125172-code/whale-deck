using System.Globalization;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldGroupResult(TavernWorldSelectionCandidate[] Candidates, TavernWorldSelectionDecision[] Decisions);

// Runs only on candidates from the attempt's authorized snapshot. Scores and timed effects are
// trusted server facts; no browser/model-provided score or random source crosses this boundary.
public static class TavernWorldGroups
{
    // The caller matches against this entry's current scan buffer with its effective settings
    // and identity expansion. Secondary keys contribute even when selective activation is off.
    public static int Score(TavernWorldEntry entry, Func<string, bool> match, Action check)
    {
        check();
        var primary = entry.Keys ?? [];
        var secondary = entry.SecondaryKeys ?? [];
        if ((long)primary.Length + secondary.Length > 8192) throw Limit();
        int Count(string[] keys)
        {
            var count = 0;
            foreach (var key in keys) { check(); if (match(key)) count++; check(); }
            return count;
        }
        var a = Count(primary); var b = Count(secondary);
        if (primary.Length == 0) return 0;
        return secondary.Length > 0 && (entry.SelectiveLogic == 0 || entry.SelectiveLogic == 3 && b == secondary.Length) ? a + b : a;
    }

    public static TavernWorldGroupResult Filter(TavernWorldSelectionCandidate[] candidates,
        TavernWorldSelectedEntry[] activated, bool useScoring, Func<TavernWorldSourceEntry, int>? score,
        Func<double> random, Action check)
    {
        check();
        if (candidates.Length > 8192 || activated.Length > 8192) throw Limit();
        var groups = new Dictionary<string, List<TavernWorldSelectionCandidate>>(StringComparer.Ordinal);
        var flags = new Dictionary<TavernWorldEntryKey, Flags>();
        var active = new HashSet<TavernWorldEntryKey>();
        var decisions = new List<TavernWorldSelectionDecision>();
        var memberships = 0;
        foreach (var item in candidates)
        {
            check();
            var key = Key(item.Source);
            if (!active.Add(key)) throw Invalid();
            var parsed = Read(item.Source.Entry.Source); flags.Add(key, parsed);
            if (parsed.Group.Length > 4096) throw Limit();
            foreach (var group in Split(parsed.Group))
            {
                check(); if (++memberships > 65536) throw Limit();
                if (!groups.TryGetValue(group, out var entries)) groups.Add(group, entries = []);
                entries.Add(item);
            }
        }
        // Object.entries enumerates canonical array-index names before other names.
        var ordered = groups.OrderBy(item => Index(item.Key).HasValue ? 0 : 1)
            .ThenBy(item => Index(item.Key) ?? 0).ToArray();
        var sticky = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (name, entries) in ordered)
        {
            check();
            var hasSticky = entries.Any(item => item.Sticky); sticky.Add(name, hasSticky);
            if (hasSticky)
                foreach (var item in entries.Where(item => !item.Sticky)) Remove(item, "group-sticky");
            foreach (var item in entries.Where(item => item.Cooldown)) Remove(item, "group-cooldown");
            foreach (var item in entries.Where(item => item.Delayed)) Remove(item, "group-delay");
        }
        foreach (var (name, entries) in ordered)
        {
            check();
            if (sticky[name] || !useScoring && !entries.Any(item => flags[Key(item.Source)].UseScoring == true)) continue;
            if (score is null) throw Invalid();
            var scores = entries.Select(item =>
            {
                check(); var value = score(item.Source); check();
                if (value is < 0 or > 8192) throw Invalid(); return value;
            }).ToArray();
            var maximum = scores.Length == 0 ? 0 : scores.Max();
            for (var index = entries.Count - 1; index >= 0; index--)
                if ((flags[Key(entries[index].Source)].UseScoring ?? useScoring) && scores[index] < maximum)
                {
                    Remove(entries[index], "group-score"); entries.RemoveAt(index);
                }
        }
        var priorGroups = activated.Select(item => Read(item.Source.Entry.Source).Group).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, entries) in ordered)
        {
            check();
            if (sticky[name]) continue;
            if (priorGroups.Contains(name)) { Keep(entries, null, "group-already-active"); continue; }
            if (entries.Count <= 1) continue;
            var priority = entries.Where(item => flags[Key(item.Source)].Override)
                .OrderByDescending(item => item.Source.Entry.Order).FirstOrDefault();
            if (priority is not null) { Keep(entries, priority, "group-priority"); continue; }
            var total = entries.Sum(item => flags[Key(item.Source)].Weight);
            var sample = random(); check();
            if (!double.IsFinite(sample) || sample is < 0 or >= 1) throw Invalid();
            var roll = sample * total; var cumulative = 0d;
            foreach (var item in entries)
            {
                check(); cumulative += flags[Key(item.Source)].Weight;
                if (roll <= cumulative) { Keep(entries, item, "group-weight"); break; }
            }
        }
        check();
        return new(candidates.Where(item => active.Contains(Key(item.Source))).ToArray(), decisions.ToArray());

        void Remove(TavernWorldSelectionCandidate item, string reason)
        {
            check();
            // The pinned JS splice(indexOf(entry),1) can remove the last unrelated entry on
            // a repeated removal (overlapping groups/timed effects). Removal here is idempotent.
            if (active.Remove(Key(item.Source))) decisions.Add(new(Key(item.Source), reason));
        }
        void Keep(List<TavernWorldSelectionCandidate> entries, TavernWorldSelectionCandidate? winner, string reason)
        {
            foreach (var item in entries)
                if (!ReferenceEquals(item, winner)) Remove(item, reason);
        }
    }

    private sealed record Flags(string Group, bool Override, double Weight, bool? UseScoring);
    private static Flags Read(JsonElement? source)
    {
        if (source is { ValueKind: not JsonValueKind.Object }) throw Invalid();
        JsonElement? Field(string name) => source is { } root && root.TryGetProperty(name, out var value) ? value : null;
        bool? Boolean(string name) => Field(name) is not { ValueKind: not JsonValueKind.Null } value ? null
            : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Invalid();
        var group = Field("group") is not { ValueKind: not JsonValueKind.Null } text ? ""
            : text.ValueKind == JsonValueKind.String ? text.GetString()! : throw Invalid();
        var weight = 100d;
        if (Field("groupWeight") is { ValueKind: not JsonValueKind.Null } number &&
            (number.ValueKind != JsonValueKind.Number || !number.TryGetDouble(out weight) || !double.IsFinite(weight) || weight is < 0 or > 10000)) throw Invalid();
        return new(group, Boolean("groupOverride") ?? false, weight, Boolean("useGroupScoring"));
    }
    private static IEnumerable<string> Split(string value)
    {
        var start = 0;
        for (var index = 0; index <= value.Length; index++)
            if (index == value.Length || value[index] == ',')
            {
                if (index > start) yield return value[start..index];
                index++;
                while (index < value.Length && WhiteSpace(value[index])) index++;
                start = index; index--;
            }
    }
    private static bool WhiteSpace(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
        >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
    private static uint? Index(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
        index < uint.MaxValue && index.ToString(CultureInfo.InvariantCulture) == value ? index : null;
    private static TavernWorldEntryKey Key(TavernWorldSourceEntry source) => new(source.Book.Id, source.Entry.Uid);
    private static ArgumentException Invalid() => new("TAVERN_WORLD_GROUP_INVALID");
    private static ArgumentException Limit() => new("TAVERN_WORLD_SELECTION_LIMIT");
}
