using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

// Only ECMAScript string/RegExp primitives live behind this interface. The scan, inputs and limits are C# authority.
public interface ITavernWorldKeywordRuntime : IDisposable
{
    string Lower(string text);
    bool? Regex(string pattern, string flags, string text);
}
public interface ITavernWorldKeywordRuntimeFactory
{
    ITavernWorldKeywordRuntime Create(CancellationToken token);
}
public sealed record TavernWorldKeywordDecision(Guid BookId, long BookVersion, int Uid, string Title, string Status, int Depth, string? SourceScope = null);
public sealed record TavernWorldKeywordScanResult(long SettingsVersion, TavernWorldScanDraft Settings,
    int Entries, int Matched, int Unresolved, long WorkBytes, TavernWorldKeywordDecision[] Items, int? NextOffset,
    string SnapshotHash, bool ActivationEvaluated = false, bool PromptApplied = false, string GenerationMode = "normal",
    TavernTimeEnvironment? MacroTime = null)
{
    internal bool UsedRandomChoice { get; init; }
    internal bool UsedTimeMacro { get; init; }
}

public sealed partial class TavernWorldKeywordScan(TavernCharacters access, ITavernConversationRepository repository,
    ITavernWorldKeywordRuntimeFactory runtimeFactory, TavernTimeOperations times)
{
    private static readonly Lock ScanLock = new();
    private static readonly HashSet<string> Running = new(StringComparer.Ordinal);

    public async Task<TavernWorldKeywordScanResult> InspectAsync(TerminalActor actor, Guid id, long version,
        TavernPersonaSelection? selection, int offset, int take, string? snapshot, CancellationToken token, string generationMode = "normal",
        TavernTimeRequest? requestedTime = null)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 1 || offset < 0 || take is < 1 or > 100 || !TavernPrompts.IsMode(generationMode))
            throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        using var lease = Acquire(actor.Subject);
        var source = await repository.ReadContextAsync(actor.Subject, id, version, token, selection)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        var timeOptions = times.Normalize(requestedTime, token);
        var hash = Fingerprint(source, selection, generationMode, timeOptions);
        var cached = snapshot is null ? null : ReadChoiceInspection(actor.Subject, hash, snapshot);
        if (cached is null && snapshot is not null && snapshot != hash) throw new InvalidOperationException("TAVERN_WORLD_SCAN_CHANGED");
        TavernWorldKeywordScanResult result;
        if (cached is not null) result = cached;
        else
        {
            using var runtime = runtimeFactory.Create(token);
            using var time = times.Capture(timeOptions, token);
            result = Evaluate(source, selection, runtime, token, generationMode, time);
            if (result.UsedRandomChoice || result.UsedTimeMacro)
            {
                // A later page must never roll again under the same snapshot.
                if (snapshot is not null) throw new InvalidOperationException("TAVERN_WORLD_SCAN_CHANGED");
                result = result with { SnapshotHash = Convert.ToHexStringLower(SHA256.HashData(RandomNumberGenerator.GetBytes(32))) };
                SaveChoiceInspection(actor.Subject, hash, result, times.Clock);
            }
            else result = result with { SnapshotHash = hash };
        }
        await access.RequireAccessAsync(actor, token);
        return result with
        {
            Items = result.Items.Skip(offset).Take(take).ToArray(),
            NextOffset = result.Items.Length > (long)offset + take ? offset + take : null
        };
    }

    public static TavernWorldKeywordScanResult Evaluate(TavernContextSource source, TavernPersonaSelection? selection,
        ITavernWorldKeywordRuntime runtime, CancellationToken token, string generationMode = "normal", TavernTimeOperation? time = null)
    {
        if (!TavernPrompts.IsMode(generationMode)) throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        var started = Stopwatch.StartNew();
        var books = source.WorldBooks?.Books ?? [];
        var settings = source.WorldBooks?.ScanSettings ?? TavernWorldScanSettingsService.Empty;
        var persona = TavernPersonaBindings.Resolve(source.Personas ?? TavernPersonas.Empty, source.Conversation, selection);
        var macros = new TavernIdentityMacros(source, persona, token, Check, time);
        var filter = TavernWorldFilters.Compile(source.Character.Id, source.WorldFilters ?? TavernWorldFilterContext.Empty, generationMode);
        var messages = source.Messages.Reverse().Take(1000).Select(message => Trim(settings.Draft.IncludeNames
            ? (message.Name ?? (message.Speaker == "user" ? persona?.Name ?? "我" : source.Character.Name)) + ": " + message.Text
            : message.Text)).ToArray();
        if (books.Sum(book => book.Draft.Entries!.Length) > 8192) throw Limit();
        long work = 0;
        var results = new List<TavernWorldKeywordDecision>();
        var buffers = new Dictionary<string, string>(StringComparer.Ordinal);
        var cachedBytes = 0;
        var note = TavernAuthorNoteComposition.ScanContent(source, token);
        var noteText = note is null ? null : macros.Expand(note, Check);
        foreach (var candidate in TavernWorldSourceOrder.Entries(source.WorldBooks ?? new([], []), settings.Draft.InsertionStrategy))
        {
            var book = candidate.Book;
            var entry = candidate.Entry;
            Check();
            var depth = settings.Draft.Depth;
            string status;
            if (!entry.Enabled) status = "disabled";
            else if (filter(entry.Source) is { } filtered) status = filtered;
            else if (entry.Constant) status = "constant";
            else if (entry.Keys!.Length == 0) status = "no-keys";
            else
            {
                try
                {
                    var options = Options(entry, settings.Draft);
                    depth = options.Depth;
                    var keys = entry.Keys.Select(key => macros.Expand(key, Check)).ToArray();
                    var secondaryKeys = entry.Selective ? entry.SecondaryKeys!.Select(key => macros.Expand(key, Check)).ToArray() : [];
                    if (keys.Concat(secondaryKeys).Any(TavernIdentityMacros.HasUnresolved) ||
                        depth > 0 && noteText is not null && TavernIdentityMacros.HasUnresolved(noteText)) status = "requires-macros";
                    else
                    {
                        var signature = JsonSerializer.Serialize(options);
                        if (!buffers.TryGetValue(signature, out var text))
                        {
                            // Depth zero deliberately excludes every additional source, matching the upstream initial buffer.
                            text = depth == 0 ? "" : "\u0001" + string.Join("\n\u0001", messages.Take(depth));
                            if (depth > 0)
                                foreach (var extra in new[] {
                                        options.Persona ? persona?.Description : null,
                                        options.Description ? source.Character.Description : null,
                                        options.Personality ? source.Character.Personality : null,
                                        options.DepthPrompt ? source.Character.DepthPrompt : null,
                                        options.Scenario ? source.Character.Scenario : null,
                                        options.Creator ? source.Character.CreatorNotes : null })
                                    if (!string.IsNullOrEmpty(extra)) text += "\n\u0001" + macros.Expand(extra, Check);
                            if (depth > 0 && !string.IsNullOrEmpty(noteText)) text += "\n\u0001" + noteText;
                            var textBytes = Encoding.UTF8.GetByteCount(text);
                            work = checked(work + textBytes);
                            if (work > 128 * 1024 * 1024) throw Limit();
                            if ((long)cachedBytes + textBytes <= 16 * 1024 * 1024)
                            {
                                buffers.Add(signature, text);
                                cachedBytes += textBytes;
                            }
                        }
                        bool Match(string key)
                        {
                            Check();
                            work = checked(work + Encoding.UTF8.GetByteCount(text));
                            if (work > 128 * 1024 * 1024) throw Limit();
                            return key.Length > 0 && MatchKey(text, Trim(key), options.CaseSensitive, options.WholeWords, runtime);
                        }
                        if (!keys.Any(Match)) status = "no-match";
                        else if (!entry.Selective || secondaryKeys.Length == 0) status = "matched";
                        else
                        {
                            var matched = entry.SelectiveLogic switch
                            {
                                0 => secondaryKeys.Any(Match),
                                1 => secondaryKeys.Any(key => !Match(key)),
                                2 => !secondaryKeys.Any(Match),
                                3 => secondaryKeys.All(Match),
                                _ => false
                            };
                            status = matched ? "matched" : "secondary-miss";
                        }
                    }
                }
                catch (ArgumentException error) when (error.Message == "TAVERN_WORLD_SCAN_ENTRY_INVALID") { status = "invalid-options"; }
                catch (TimeoutException) { status = "regex-timeout"; }
            }
            results.Add(new(book.Id, book.Version, entry.Uid, entry.Title!, status, depth, candidate.Scope));
        }
        Check();
        return new(settings.Version, settings.Draft, results.Count, results.Count(row => row.Status is "matched" or "constant"),
            results.Count(row => row.Status is "requires-macros" or "invalid-options" or "regex-timeout" or "invalid-filter" or "requires-filter-mapping"),
            work, results.ToArray(), null, "", GenerationMode: generationMode, MacroTime: macros.UsedTimeMacro ? time?.Snapshot : null)
        { UsedRandomChoice = macros.UsedRandomChoice, UsedTimeMacro = macros.UsedTimeMacro };

        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (started.Elapsed > TimeSpan.FromSeconds(2)) throw Limit();
        }
    }

    public static bool MatchKey(string text, string key, bool caseSensitive, bool wholeWords, ITavernWorldKeywordRuntime runtime)
    {
        var slash = key.LastIndexOf('/');
        if (key.StartsWith('/') && slash > 1 && key[(slash + 1)..].All(flag => "gimsuy".Contains(flag, StringComparison.Ordinal)))
        {
            var pattern = key[1..slash];
            var validDelimiter = !pattern.Where((character, index) => character == '/' && (index == 0 || pattern[index - 1] != '\\')).Any();
            if (validDelimiter)
            {
                var escaped = pattern.IndexOf("\\/", StringComparison.Ordinal);
                if (escaped >= 0) pattern = pattern[..escaped] + "/" + pattern[(escaped + 2)..];
                var found = runtime.Regex(pattern, key[(slash + 1)..], text);
                if (found.HasValue) return found.Value;
            }
        }
        if (!caseSensitive) { text = runtime.Lower(text); key = runtime.Lower(key); }
        if (!wholeWords || key.Any(IsJsWhitespace)) return text.Contains(key, StringComparison.Ordinal);
        for (var index = text.IndexOf(key, StringComparison.Ordinal); index >= 0;)
        {
            var end = index + key.Length;
            if ((index == 0 || !Word(text[index - 1])) && (end == text.Length || !Word(text[end]))) return true;
            if (index == text.Length) break;
            index = text.IndexOf(key, index + 1, StringComparison.Ordinal);
        }
        return false;
        static bool Word(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    }

    internal sealed record ScanOptions(int Depth, bool CaseSensitive, bool WholeWords, bool Persona, bool Description,
        bool Personality, bool DepthPrompt, bool Scenario, bool Creator);

    internal static ScanOptions Options(TavernWorldEntry entry, TavernWorldScanDraft defaults)
    {
        var source = entry.Source;
        JsonElement? Field(string key) => source is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(key, out var value) ? value : null;
        bool Flag(string key, bool fallback = false) => Field(key) is not { ValueKind: not JsonValueKind.Null } value ? fallback
            : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw InvalidEntry();
        var depth = defaults.Depth;
        if (Field("scanDepth") is { ValueKind: not JsonValueKind.Null } value)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out depth) || depth is < 0 or > 1000) throw InvalidEntry();
        }
        return new(depth, Flag("caseSensitive", defaults.CaseSensitive), Flag("matchWholeWords", defaults.WholeWords),
            Flag("matchPersonaDescription"), Flag("matchCharacterDescription"), Flag("matchCharacterPersonality"),
            Flag("matchCharacterDepthPrompt"), Flag("matchScenario"), Flag("matchCreatorNotes"));
    }

    private static bool IsJsWhitespace(char c) => c is >= '\u0009' and <= '\u000d' or '\u0020' or '\u00a0' or '\u1680' or
        >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
    internal static string Trim(string text)
    {
        var first = 0; var last = text.Length;
        while (first < last && IsJsWhitespace(text[first])) first++;
        while (last > first && IsJsWhitespace(text[last - 1])) last--;
        return text[first..last];
    }

    private static string Fingerprint(TavernContextSource source, TavernPersonaSelection? selection, string generationMode,
        TavernTimeRequest time)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var text in new[] { "WhaleDeck.WorldScan.v12", source.ChoiceSeed ?? "", generationMode, JsonSerializer.Serialize(source.WorldFilters),
            JsonSerializer.Serialize(source.AuthorNote),
            JsonSerializer.Serialize(source.Templates),
            JsonSerializer.Serialize(source.IdleTime), JsonSerializer.Serialize(time),
            JsonSerializer.Serialize(source.HistoryMacros), JsonSerializer.Serialize(source.Prompts),
            TavernIdentityMacros.Profile, source.Conversation.Id.ToString("D"),
            source.Conversation.Version.ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(source.Character),
            JsonSerializer.Serialize(source.Personas), JsonSerializer.Serialize(selection), JsonSerializer.Serialize(source.WorldBooks) }) Append(text);
        foreach (var message in source.Messages) Append(JsonSerializer.Serialize(message));
        return Convert.ToHexString(hash.GetHashAndReset());
        void Append(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text); Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length); hash.AppendData(size); hash.AppendData(bytes);
        }
    }

    private static ArgumentException InvalidEntry() => new("TAVERN_WORLD_SCAN_ENTRY_INVALID");
    private static ArgumentException Limit() => new("TAVERN_WORLD_SCAN_LIMIT");

    private static ScanLease Acquire(string owner)
    {
        lock (ScanLock)
        {
            if (Running.Count >= 4 || !Running.Add(owner)) throw new InvalidOperationException("TAVERN_WORLD_SCAN_BUSY");
            return new ScanLease(owner);
        }
    }

    private sealed class ScanLease(string owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (ScanLock) Running.Remove(owner);
        }
    }
}
