using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public readonly record struct TavernWorldEntryKey(Guid BookId, int Uid);
public sealed record TavernWorldSelectionOptions(int MaximumContextTokens, double BudgetPercent = 25, int BudgetCap = 0,
    TavernTokenizer Tokenizer = TavernTokenizer.Cl100kBase, bool UseGroupScoring = false);
public sealed record TavernWorldSelectionCandidate(TavernWorldSourceEntry Source, bool Sticky = false, bool Cooldown = false, bool Delayed = false);
public sealed record TavernWorldSelectedEntry(TavernWorldSourceEntry Source, string Content);
public sealed record TavernWorldSelectionDecision(TavernWorldEntryKey Key, string Status);
public sealed record TavernWorldSelectionPass(TavernWorldSelectedEntry[] Selected, TavernWorldSelectedEntry[] SuccessfulCandidates,
    TavernWorldSelectionDecision[] Decisions, int TokenBudget, bool BudgetOverflowed, int RandomDraws, long WorkBytes);

// In-memory component of one authoritative generation attempt, not a persistence or HTTP boundary.
// The caller supplies already authorized, matched and source-ordered candidates.
// Timed-effect facts must come from the attempt's own snapshot, never from a model/client flag.
public sealed class TavernWorldSelectionAttempt
{
    private readonly TavernWorldSelectionOptions options;
    private readonly ITavernTextTokenizer tokenizer;
    private readonly Func<double> draw;
    private readonly CancellationToken token;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly Dictionary<TavernWorldEntryKey, TavernWorldSelectedEntry> selected = [];
    private readonly HashSet<TavernWorldEntryKey> failed = [];
    private readonly HashSet<TavernWorldEntryKey> observed = [];
    private readonly Dictionary<TavernWorldEntryKey, string> expandedContent = [];
    private readonly Dictionary<Guid, long> versions = [];
    private bool overflowed;
    private bool faulted;
    private int running;
    private int draws;
    private long work;
    private long expandedBytes;
    public int TokenBudget { get; }

    public TavernWorldSelectionAttempt(TavernWorldSelectionOptions options, ITavernTextTokenizer tokenizer,
        CancellationToken token, Func<double>? random = null)
    {
        if (options.MaximumContextTokens is < 1 or > 1000000 || !double.IsFinite(options.BudgetPercent) ||
            options.BudgetPercent is < 0 or > 100 || options.BudgetCap is < 0 or > 1000000 || !Enum.IsDefined(options.Tokenizer))
            throw new ArgumentException("TAVERN_WORLD_SELECTION_INVALID");
        this.options = options; this.tokenizer = tokenizer; this.token = token; draw = random ?? Random.Shared.NextDouble;
        // ECMAScript Math.round for a nonnegative finite percentage, including the fallback of one.
        var budget = Math.Max(1, checked((int)Math.Round(options.BudgetPercent * options.MaximumContextTokens / 100,
            MidpointRounding.AwayFromZero)));
        TokenBudget = options.BudgetCap > 0 ? Math.Min(budget, options.BudgetCap) : budget;
    }

    public TavernWorldSelectedEntry[] Selected
    {
        get
        {
            if (Interlocked.Exchange(ref running, 1) != 0) throw new InvalidOperationException("TAVERN_WORLD_SELECTION_BUSY");
            try
            {
                Healthy(); Check();
                return selected.Values.ToArray();
            }
            finally { Volatile.Write(ref running, 0); }
        }
    }

    // A caller cannot retry a faulted attempt and thereby re-roll its failed probability checks.
    public TavernWorldSelectionPass RunPass(TavernWorldSelectionCandidate[] candidates, string previousRecursiveText,
        Func<TavernWorldSourceEntry, string> expand, Func<TavernWorldSourceEntry, int>? score = null)
    {
        if (Interlocked.Exchange(ref running, 1) != 0) throw new InvalidOperationException("TAVERN_WORLD_SELECTION_BUSY");
        try
        {
            Healthy(); Check();
            if (candidates.Length > 8192) throw Limit();
            if (candidates.Any(item => item.Source.Book.Id == Guid.Empty || item.Source.Book.Version < 1 ||
                    item.Source.Entry.Uid < 0 || !item.Source.Entry.Enabled) ||
                candidates.Select(item => Key(item.Source)).Distinct().Count() != candidates.Length)
                throw Invalid();
            if (observed.Concat(candidates.Select(item => Key(item.Source))).Distinct().Count() > 8192) throw Limit();
            foreach (var book in candidates.Select(item => item.Source.Book).GroupBy(book => book.Id))
                if (book.Select(item => item.Version).Distinct().Count() != 1 ||
                    versions.TryGetValue(book.Key, out var version) && version != book.First().Version)
                    throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
            var pending = candidates.Where(item => !selected.ContainsKey(Key(item.Source)) && !failed.Contains(Key(item.Source)))
                .OrderByDescending(item => item.Sticky).ToArray();
            var parsedByKey = pending.ToDictionary(item => Key(item.Source), item => { Check(); return Parse(item.Source.Entry.Source); });
            var grouped = TavernWorldGroups.Filter(pending, selected.Values.ToArray(), options.UseGroupScoring, score, NextRandom, Check);
            pending = grouped.Candidates;
            var parsed = pending.Select(item => parsedByKey[Key(item.Source)]).ToArray();
            var newSelected = new List<TavernWorldSelectedEntry>();
            var newFailed = new HashSet<TavernWorldEntryKey>();
            var newExpandedContent = new Dictionary<TavernWorldEntryKey, string>();
            var successful = new List<TavernWorldSelectedEntry>();
            var decisions = new List<TavernWorldSelectionDecision>(grouped.Decisions);
            var nextOverflow = overflowed;
            var newContent = new StringBuilder();
            var previousTokens = Count(previousRecursiveText);
            var ignoresBudget = parsed.Count(item => item.IgnoreBudget);
            for (var index = 0; index < pending.Length; index++)
            {
                Check();
                var item = pending[index]; var flags = parsed[index]; var key = Key(item.Source);
                ignoresBudget -= flags.IgnoreBudget ? 1 : 0;
                if (nextOverflow && !flags.IgnoreBudget)
                {
                    decisions.Add(new(key, "budget-skipped"));
                    successful.Add(new(item.Source, RetainedContent(item.Source)));
                    // Preserve the upstream no-further-roll/no-expansion boundary once no bypass remains.
                    if (ignoresBudget == 0)
                    {
                        foreach (var remaining in pending[(index + 1)..])
                        {
                            decisions.Add(new(Key(remaining.Source), "budget-skipped"));
                            successful.Add(new(remaining.Source, RetainedContent(remaining.Source)));
                        }
                        break;
                    }
                    continue;
                }
                if (flags.UseProbability && flags.Probability != 100 && !item.Sticky)
                {
                    var sample = NextRandom();
                    if (sample * 100 > flags.Probability)
                    {
                        newFailed.Add(key); decisions.Add(new(key, "probability-miss")); continue;
                    }
                }
                var content = expand(item.Source) ?? throw Invalid(); Check();
                expandedBytes = checked(expandedBytes + Encoding.UTF8.GetByteCount(content) + 1);
                if (expandedBytes > 16 * 1024 * 1024) throw Limit();
                newExpandedContent.Add(key, content);
                newContent.Append(content).Append('\n');
                var expanded = new TavernWorldSelectedEntry(item.Source, content);
                successful.Add(expanded);
                // Append before checking: equality overflows, including the appended newline.
                // A rejected entry's text stays in this pass's buffer, as in the reference implementation.
                if (!flags.IgnoreBudget && (long)previousTokens + Count(newContent.ToString()) >= TokenBudget)
                {
                    nextOverflow = true; decisions.Add(new(key, "budget-exceeded")); continue;
                }
                newSelected.Add(expanded); decisions.Add(new(key, "selected"));
            }
            Check();
            if ((long)selected.Count + newSelected.Count + failed.Count + newFailed.Count > 8192) throw Limit();
            foreach (var item in newSelected) selected.Add(Key(item.Source), item);
            foreach (var item in newExpandedContent) expandedContent[item.Key] = item.Value;
            failed.UnionWith(newFailed); overflowed = nextOverflow;
            observed.UnionWith(candidates.Select(item => Key(item.Source)));
            foreach (var book in candidates.Select(item => item.Source.Book)) versions[book.Id] = book.Version;
            return new(newSelected.ToArray(), successful.ToArray(), decisions.ToArray(), TokenBudget, overflowed, draws, work);
        }
        catch { faulted = true; throw; }
        finally { Volatile.Write(ref running, 0); }
    }

    // The reference retains expansion even when budget admission fails. Keep that attempt-local
    // value for later recursion bookkeeping without modifying the persisted source entry.
    private string RetainedContent(TavernWorldSourceEntry source) =>
        expandedContent.TryGetValue(Key(source), out var content) ? content : source.Entry.Content ?? "";

    private double NextRandom()
    {
        Check(); var sample = draw(); Check();
        if (!double.IsFinite(sample) || sample is < 0 or >= 1) throw Invalid();
        draws++;
        return sample;
    }

    private int Count(string text)
    {
        Check(); var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes > 16 * 1024 * 1024) throw Limit();
        work = checked(work + bytes);
        if (work > 128 * 1024 * 1024) throw Limit();
        var count = tokenizer.Count(text, options.Tokenizer); Check();
        if (count < 0) throw Invalid();
        return count;
    }

    private void Check()
    {
        token.ThrowIfCancellationRequested();
        if (elapsed.Elapsed > TimeSpan.FromSeconds(2)) throw Limit();
    }
    private void Healthy()
    {
        if (faulted) throw new InvalidOperationException("TAVERN_WORLD_SELECTION_FAULTED");
    }
    private static TavernWorldEntryKey Key(TavernWorldSourceEntry item) => new(item.Book.Id, item.Entry.Uid);
    private sealed record EntryFlags(bool UseProbability, double Probability, bool IgnoreBudget);
    private static EntryFlags Parse(JsonElement? source)
    {
        if (source is { ValueKind: not JsonValueKind.Object }) throw Invalid();
        JsonElement? Field(string key) => source is { } root && root.TryGetProperty(key, out var value) ? value : null;
        bool Flag(string key) => Field(key) is not { ValueKind: not JsonValueKind.Null } value ? false
            : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Invalid();
        var useProbability = Flag("useProbability");
        var probability = 100d;
        if (useProbability && Field("probability") is { } value)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out probability) ||
                !double.IsFinite(probability) || probability is < 0 or > 100) throw Invalid();
        }
        else if (useProbability) throw Invalid();
        return new(useProbability, probability, Flag("ignoreBudget"));
    }
    private static ArgumentException Invalid() => new("TAVERN_WORLD_SELECTION_INVALID");
    private static ArgumentException Limit() => new("TAVERN_WORLD_SELECTION_LIMIT");
}
