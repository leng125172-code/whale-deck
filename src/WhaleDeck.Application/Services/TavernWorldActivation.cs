using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public enum TavernWorldScanState { None, Initial, Recursion, MinimumActivations }
public sealed record TavernWorldTimedFact(bool Sticky = false, bool Cooldown = false, bool Delayed = false);
public sealed record TavernWorldActivationOptions(TavernWorldSelectionOptions Selection, bool Recursive = false,
    int MaximumSteps = 0, int MinimumActivations = 0, int MinimumDepthMaximum = 0);
public sealed record TavernWorldActivationPass(int Number, TavernWorldScanState Current, TavernWorldScanState Next,
    int Depth, int RecursionDelayLevel, TavernWorldSelectionPass Selection);
public sealed record TavernWorldActivationResult(TavernWorldSelectedEntry[] Selected, TavernWorldActivationPass[] Passes,
    int TokenBudget, bool BudgetOverflowed, bool MinimumSatisfied, string StopReason, long WorkBytes, bool PromptApplied = false,
    long SettingsVersion = 0, bool ShowOverflowAlert = false);

// Pure, attempt-local orchestration over an already authorized, consistent private snapshot.
// The eventual generation service must reauthorize before dispatch/persistence; this is not an HTTP boundary.
public static class TavernWorldActivation
{
    public static TavernWorldTimedPreparation EvaluateTimedConfigured(TavernContextSource source, TavernPersonaSelection? personaSelection,
        int maximumContextTokens, TavernTokenizer encoding, ITavernWorldKeywordRuntime runtime, ITavernTextTokenizer tokenizer,
        CancellationToken token, Func<double>? random = null, string generationMode = "normal", bool dryRun = false,
        TavernTimeOperation? time = null)
    {
        var timeline = TavernWorldTimedEffects.Create(source, token, dryRun);
        var result = EvaluateConfigured(source, personaSelection, maximumContextTokens, encoding, runtime, tokenizer,
            token, timeline.Facts, random, generationMode, time: time);
        var state = timeline.Complete(result.Selected.Select(item => Key(item.Source)));
        return new(TavernWorldTimedActivation.Fingerprint(source, token, time?.Environment), source.TimedWorld?.Version ?? 0,
            result, state, dryRun, time?.Environment);
    }

    // Resolve configuration from the same private snapshot as books and history. Context size and
    // tokenizer remain trusted request/provider inputs, never persisted as a global model budget.
    public static TavernWorldActivationResult EvaluateConfigured(TavernContextSource source, TavernPersonaSelection? personaSelection,
        int maximumContextTokens, TavernTokenizer encoding, ITavernWorldKeywordRuntime runtime, ITavernTextTokenizer tokenizer,
        CancellationToken token, IReadOnlyDictionary<TavernWorldEntryKey, TavernWorldTimedFact>? timedFacts = null,
        Func<double>? random = null, string generationMode = "normal", string[]? injections = null, TavernTimeOperation? time = null)
    {
        token.ThrowIfCancellationRequested();
        var settings = source.WorldBooks?.ScanSettings ?? TavernWorldScanSettingsService.Empty;
        var draft = settings.Draft; TavernWorldScanSettingsService.Validate(draft);
        var result = Evaluate(source, personaSelection,
            new(new(maximumContextTokens, draft.BudgetPercent, draft.BudgetCap, encoding, draft.UseGroupScoring),
                draft.Recursive, draft.MaximumSteps, draft.MinimumActivations, draft.MinimumDepthMaximum),
            runtime, tokenizer, token, timedFacts, random, generationMode, injections, time);
        return result with { SettingsVersion = settings.Version, ShowOverflowAlert = draft.NotifyOnOverflow && result.BudgetOverflowed };
    }

    public static TavernWorldActivationResult Evaluate(TavernContextSource source, TavernPersonaSelection? personaSelection,
        TavernWorldActivationOptions options, ITavernWorldKeywordRuntime runtime, ITavernTextTokenizer tokenizer, CancellationToken token,
        IReadOnlyDictionary<TavernWorldEntryKey, TavernWorldTimedFact>? timedFacts = null, Func<double>? random = null,
        string generationMode = "normal", string[]? injections = null, TavernTimeOperation? time = null)
    {
        var started = Stopwatch.StartNew(); long work = 0;
        void Check() { token.ThrowIfCancellationRequested(); if (started.Elapsed > TimeSpan.FromSeconds(2)) throw Limit(); }
        void Charge(string text)
        {
            Check(); var bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes > 16 * 1024 * 1024 || (work = checked(work + bytes)) > 128 * 1024 * 1024) throw Limit();
        }
        string Combine(IEnumerable<string> values, string separator)
        {
            var builder = new StringBuilder(); long bytes = 0; var firstValue = true;
            void Append(string value)
            {
                Check(); bytes = checked(bytes + Encoding.UTF8.GetByteCount(value));
                if (bytes > 16 * 1024 * 1024) throw Limit();
                builder.Append(value);
            }
            foreach (var value in values) { if (!firstValue) Append(separator); Append(value); firstValue = false; }
            return builder.ToString();
        }
        Check();
        if (options.MaximumSteps is < 0 or > 1000 || options.MinimumActivations is < 0 or > 8192 ||
            options.MinimumDepthMaximum is < 0 or > 1000 || options.MaximumSteps > 0 && options.MinimumActivations > 0 ||
            !TavernPrompts.IsMode(generationMode)) throw new ArgumentException("TAVERN_WORLD_ACTIVATION_INVALID");
        var context = source.WorldBooks ?? new([], []);
        var defaults = (context.ScanSettings ?? TavernWorldScanSettingsService.Empty).Draft;
        if (defaults.Depth is < 0 or > 1000) throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        if (context.Books.Sum(book => (long)book.Draft.Entries!.Length) > 8192) throw Limit();
        var entries = TavernWorldSourceOrder.Entries(context, defaults.InsertionStrategy);
        var keys = entries.Select(Key).ToHashSet();
        if (timedFacts is not null && (timedFacts.Count > 8192 || timedFacts.Keys.Any(key => !keys.Contains(key))))
            throw new ArgumentException("TAVERN_WORLD_TIMED_SNAPSHOT_INVALID");
        var flags = entries.ToDictionary(Key, item => { Check(); return Read(item.Entry.Source); });
        if (timedFacts is null && entries.Any(item => item.Entry.Enabled && flags[Key(item)].NeedsTimedFacts))
            throw new InvalidOperationException("TAVERN_WORLD_TIMED_SNAPSHOT_REQUIRED");
        var decorations = entries.ToDictionary(Key, item => Decorators(item.Entry.Content ?? "", Check));
        var persona = TavernPersonaBindings.Resolve(source.Personas ?? TavernPersonas.Empty, source.Conversation, personaSelection);
        var macros = new TavernIdentityMacros(source, persona, token, Check, time);
        string Expand(string text)
        {
            Check(); var expanded = macros.Expand(text, Check); Charge(expanded);
            if (TavernIdentityMacros.HasUnresolved(expanded)) throw new InvalidOperationException("TAVERN_WORLD_ACTIVATION_REQUIRES_MACROS");
            return expanded;
        }
        var filter = TavernWorldFilters.Compile(source.Character.Id, source.WorldFilters ?? TavernWorldFilterContext.Empty, generationMode);
        var raw = source.Messages.Reverse().Take(1000).Select(message => defaults.IncludeNames
            ? (message.Name ?? (message.Speaker == "user" ? persona?.Name ?? "我" : source.Character.Name)) + ": " + message.Text
            : message.Text).ToArray();
        var last = Array.FindLastIndex(raw, value => value.Length > 0);
        var messages = raw.Take(last + 1).Select(TavernWorldKeywordScan.Trim).ToArray();
        foreach (var message in messages) Charge(message);
        var note = TavernAuthorNoteComposition.ScanContent(source, token);
        if ((long)(injections?.Length ?? 0) + (note is null ? 0 : 1) > 8192) throw Limit();
        var injected = note is null ? injections ?? [] : new[] { note }.Concat(injections ?? []).ToArray();
        if (injected.Length > 8192) throw Limit();
        var expandedInjections = new List<string>(); long injectionBytes = 0;
        foreach (var injection in injected)
        {
            var expanded = Expand(injection); injectionBytes += Encoding.UTF8.GetByteCount(expanded) + 2;
            if (injectionBytes > 16 * 1024 * 1024) throw Limit();
            expandedInjections.Add(expanded);
        }
        injected = expandedInjections.ToArray();
        var attempt = new TavernWorldSelectionAttempt(options.Selection, new ChargedTokenizer(tokenizer, Charge), token, random);
        var recursion = new List<string>(); var allText = ""; long recursionBytes = 0;
        var levels = new Queue<int>(flags.Values.Select(item => item.DelayUntilRecursion).Where(value => value > 0).Distinct().Order());
        var level = levels.TryDequeue(out var first) ? first : 0;
        var state = entries.Length == 0 ? TavernWorldScanState.None : TavernWorldScanState.Initial;
        var passes = new List<TavernWorldActivationPass>();
        var failed = new HashSet<TavernWorldEntryKey>(); var chosen = new HashSet<TavernWorldEntryKey>();
        var skew = 0; var overflow = false; var stop = "complete"; long decisions = 0;
        while (state != TavernWorldScanState.None)
        {
            Check();
            if (options.MaximumSteps > 0 && passes.Count >= options.MaximumSteps) { stop = "maximum-steps"; break; }
            if (passes.Count >= 8192) throw Limit();
            var current = state;
            var buffers = new Dictionary<TavernWorldKeywordScan.ScanOptions, string>(); long cached = 0;
            TavernWorldKeywordScan.ScanOptions Settings(TavernWorldSourceEntry item) =>
                TavernWorldKeywordScan.Options(item.Entry, defaults with { Depth = defaults.Depth + skew });
            string Buffer(TavernWorldSourceEntry item)
            {
                var settings = Settings(item);
                if (buffers.TryGetValue(settings, out var found)) return found;
                var depth = Math.Min(settings.Depth, 1000);
                var text = "";
                if (depth > 0)
                {
                    var parts = new List<string> { "\u0001" }; var firstMessage = true;
                    foreach (var message in messages.Take(depth))
                    { if (!firstMessage) parts.Add("\n\u0001"); parts.Add(message); firstMessage = false; }
                    foreach (var extra in new[] { settings.Persona ? persona?.Description : null,
                        settings.Description ? source.Character.Description : null, settings.Personality ? source.Character.Personality : null,
                        settings.DepthPrompt ? source.Character.DepthPrompt : null, settings.Scenario ? source.Character.Scenario : null,
                        settings.Creator ? source.Character.CreatorNotes : null })
                        if (!string.IsNullOrEmpty(extra)) { parts.Add("\n\u0001"); parts.Add(Expand(extra)); }
                    foreach (var injection in injected) { parts.Add("\n\u0001"); parts.Add(injection); }
                    if (recursion.Count > 0 && current != TavernWorldScanState.MinimumActivations)
                        foreach (var recursionText in recursion) { parts.Add("\n\u0001"); parts.Add(recursionText); }
                    text = Combine(parts, "");
                }
                Charge(text); var bytes = Encoding.UTF8.GetByteCount(text);
                if (cached + bytes <= 16 * 1024 * 1024) { buffers.Add(settings, text); cached += bytes; }
                return text;
            }
            bool Match(TavernWorldSourceEntry item, string key)
            {
                Check(); var text = Buffer(item); Charge(text); var settings = Settings(item);
                return TavernWorldKeywordScan.MatchKey(text, key, settings.CaseSensitive, settings.WholeWords, runtime);
            }
            var candidates = new List<TavernWorldSelectionCandidate>();
            foreach (var item in entries)
            {
                Check(); var key = Key(item); var entry = item.Entry; var flag = flags[key];
                if (chosen.Contains(key) || failed.Contains(key) || !entry.Enabled) continue;
                if (filter(entry.Source) is { } filtered)
                {
                    if (filtered is "invalid-filter" or "requires-filter-mapping")
                        throw new InvalidOperationException("TAVERN_WORLD_ACTIVATION_FILTER_UNRESOLVED");
                    continue;
                }
                var effect = timedFacts?.GetValueOrDefault(key) ?? new TavernWorldTimedFact();
                if (effect.Delayed || effect.Cooldown && !effect.Sticky) continue;
                if (!effect.Sticky && (current != TavernWorldScanState.Recursion && flag.DelayUntilRecursion > 0 ||
                    current == TavernWorldScanState.Recursion && flag.DelayUntilRecursion > level ||
                    current == TavernWorldScanState.Recursion && options.Recursive && flag.ExcludeRecursion)) continue;
                var markers = decorations[key].Markers;
                if (!markers.Contains("@@activate", StringComparer.Ordinal))
                {
                    if (markers.Contains("@@dont_activate", StringComparer.Ordinal)) continue;
                    if (!entry.Constant && !effect.Sticky)
                    {
                        bool Hit(string value) { var expanded = Expand(value); return expanded.Length > 0 && Match(item, TavernWorldKeywordScan.Trim(expanded)); }
                        if (!entry.Keys!.Any(Hit)) continue;
                        var secondary = entry.SecondaryKeys!;
                        if (entry.Selective && secondary.Length > 0 && !(entry.SelectiveLogic switch
                        {
                            0 => secondary.Any(Hit),
                            1 => secondary.Any(value => !Hit(value)),
                            2 => !secondary.Any(Hit),
                            3 => secondary.All(Hit),
                            _ => false
                        })) continue;
                    }
                }
                candidates.Add(new(item, effect.Sticky, effect.Cooldown, effect.Delayed));
            }
            var pass = attempt.RunPass(candidates.ToArray(), allText,
                item => Expand(decorations[Key(item)].Content), item => TavernWorldGroups.Score(item.Entry, key => Match(item, key), Check));
            foreach (var item in pass.Selected) chosen.Add(Key(item.Source));
            foreach (var item in pass.Decisions.Where(item => item.Status == "probability-miss")) failed.Add(item.Key);
            decisions += pass.Decisions.Length + pass.SuccessfulCandidates.Length;
            if (decisions > 65536) throw Limit();
            overflow = pass.BudgetOverflowed;
            var successful = pass.SuccessfulCandidates.Where(item => !flags[Key(item.Source)].PreventRecursion).ToArray();
            var next = options.Recursive && !overflow && (successful.Length > 0 ||
                current == TavernWorldScanState.MinimumActivations && recursion.Count > 0) ? TavernWorldScanState.Recursion : TavernWorldScanState.None;
            if (next == TavernWorldScanState.None && !overflow && chosen.Count < options.MinimumActivations)
            {
                var depth = defaults.Depth + skew;
                if (!(options.MinimumDepthMaximum > 0 && depth > options.MinimumDepthMaximum || depth > Math.Min(source.Messages.Length, 1000)))
                { next = TavernWorldScanState.MinimumActivations; skew++; }
            }
            if (next == TavernWorldScanState.None && levels.TryDequeue(out var delayed))
            { next = TavernWorldScanState.Recursion; level = delayed; }
            if (next != TavernWorldScanState.None)
            {
                var text = Combine(successful.Select(item => item.Content), "\n");
                if (text.Length > 0)
                {
                    Charge(text); recursionBytes += Encoding.UTF8.GetByteCount(text);
                    if (recursionBytes > 16 * 1024 * 1024) throw Limit();
                    recursion.Add(text); allText = Combine([text, "\n", allText], ""); Charge(allText);
                }
            }
            passes.Add(new(passes.Count + 1, current, next, defaults.Depth + skew, level, pass));
            state = next;
        }
        Check();
        return new(attempt.Selected, passes.ToArray(), attempt.TokenBudget, overflow, chosen.Count >= options.MinimumActivations, stop, work);
    }

    private sealed record RecursionFlags(bool ExcludeRecursion, bool PreventRecursion, int DelayUntilRecursion, bool NeedsTimedFacts);
    private static RecursionFlags Read(JsonElement? source)
    {
        if (source is { ValueKind: not JsonValueKind.Object }) throw Invalid();
        JsonElement? Field(string name) => source is { } root && root.TryGetProperty(name, out var value) ? value : null;
        bool Flag(string name) => Field(name) is not { ValueKind: not JsonValueKind.Null } value ? false
            : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Invalid();
        var delay = 0;
        if (Field("delayUntilRecursion") is { ValueKind: not JsonValueKind.Null } level)
        {
            if (level.ValueKind == JsonValueKind.True) delay = 1;
            else if (level.ValueKind != JsonValueKind.False && (level.ValueKind != JsonValueKind.Number || !level.TryGetInt32(out delay) || delay is < 0 or > 1000)) throw Invalid();
        }
        var needs = false;
        foreach (var name in new[] { "sticky", "cooldown", "delay" })
            if (Field(name) is { ValueKind: not JsonValueKind.Null and not JsonValueKind.False } duration)
            { if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var count) || count is < 0 or > 1000000) throw Invalid(); needs |= count > 0; }
        return new(Flag("excludeRecursion"), Flag("preventRecursion"), delay, needs);
    }
    private sealed record Decoration(string[] Markers, string Content);
    private static Decoration Decorators(string content, Action check)
    {
        if (!content.StartsWith("@@", StringComparison.Ordinal)) return new([], content);
        var lines = content.Split('\n'); var markers = new List<string>(); var fallback = false; var body = content;
        for (var index = 0; index < lines.Length; index++)
        {
            check(); var line = lines[index];
            if (!line.StartsWith("@@", StringComparison.Ordinal)) { body = string.Join('\n', lines[index..]); break; }
            if (line.StartsWith("@@@", StringComparison.Ordinal) && !fallback) continue;
            var actual = line.StartsWith("@@@", StringComparison.Ordinal) ? line[1..] : line;
            if (actual.StartsWith("@@activate", StringComparison.Ordinal) || actual.StartsWith("@@dont_activate", StringComparison.Ordinal))
            { markers.Add(actual); fallback = false; }
            else fallback = true;
        }
        return new(markers.ToArray(), body);
    }
    private sealed class ChargedTokenizer(ITavernTextTokenizer tokenizer, Action<string> charge) : ITavernTextTokenizer
    { public int Count(string text, TavernTokenizer encoding) { charge(text); return tokenizer.Count(text, encoding); } }
    private static TavernWorldEntryKey Key(TavernWorldSourceEntry item) => new(item.Book.Id, item.Entry.Uid);
    private static ArgumentException Invalid() => new("TAVERN_WORLD_ACTIVATION_INVALID");
    private static ArgumentException Limit() => new("TAVERN_WORLD_ACTIVATION_LIMIT");
}
