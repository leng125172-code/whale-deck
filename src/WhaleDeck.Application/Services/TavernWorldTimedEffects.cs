using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldTimedEffect(TavernWorldEntryKey Key, string Fingerprint, int Start, int End, bool Protected = false);
public sealed record TavernWorldTimedState(TavernWorldTimedEffect[] Sticky, TavernWorldTimedEffect[] Cooldown)
{
    public static TavernWorldTimedState Empty => new([], []);
}
public sealed record TavernWorldTimedSnapshot(long Version, TavernWorldTimedState State)
{
    public static TavernWorldTimedSnapshot Empty => new(0, TavernWorldTimedState.Empty);
}
public sealed record TavernWorldTimedEntry(TavernWorldEntryKey Key, string Fingerprint, int Sticky, int Cooldown, int Delay);

// An attempt owns detached copies. Reading/checking never changes a conversation or imported metadata.
// Persist Complete's result with the same authorized context and timed-state versions, never client facts.
public sealed class TavernWorldTimedEffects
{
    public const int MaximumEntries = 8192;
    public const int MaximumEffects = 16384;
    public const int MaximumStateBytes = 4 * 1024 * 1024;
    public const int MaximumMessageCount = int.MaxValue - 1000000;
    private readonly Dictionary<TavernWorldEntryKey, TavernWorldTimedEntry> entries;
    private readonly Dictionary<TavernWorldEntryKey, TavernWorldTimedEffect> sticky;
    private readonly Dictionary<TavernWorldEntryKey, TavernWorldTimedEffect> cooldown;
    private readonly TavernWorldTimedState original;
    private readonly int count;
    private readonly bool dryRun;
    private readonly CancellationToken token;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    public IReadOnlyDictionary<TavernWorldEntryKey, TavernWorldTimedFact> Facts { get; }

    public TavernWorldTimedEffects(int messageCount, TavernWorldTimedEntry[] configured,
        TavernWorldTimedState state, CancellationToken cancellationToken, bool isDryRun = false)
    {
        token = cancellationToken; Check();
        if (messageCount is < 0 or > MaximumMessageCount || configured.Length > MaximumEntries) throw Invalid();
        Validate(state, token);
        count = messageCount; dryRun = isDryRun;
        entries = new(configured.Length);
        var hashes = new Dictionary<string, TavernWorldTimedEntry>(StringComparer.Ordinal);
        foreach (var entry in configured)
        {
            Check();
            if (!KeyValid(entry.Key) || !HashValid(entry.Fingerprint) || entry.Sticky is < 0 or > 1000000 ||
                entry.Cooldown is < 0 or > 1000000 || entry.Delay is < 0 or > 1000000 || !entries.TryAdd(entry.Key, entry) ||
                !hashes.TryAdd(entry.Fingerprint, entry)) throw Invalid();
        }
        original = Copy(state);
        sticky = state.Sticky.ToDictionary(item => item.Key);
        cooldown = state.Cooldown.ToDictionary(item => item.Key);
        var stickyActive = new HashSet<TavernWorldEntryKey>();
        var cooldownActive = new HashSet<TavernWorldEntryKey>();
        if (!dryRun)
        {
            Inspect(sticky, true, stickyActive);
            Inspect(cooldown, false, cooldownActive);
        }
        Facts = new ReadOnlyDictionary<TavernWorldEntryKey, TavernWorldTimedFact>(configured.ToDictionary(item => item.Key,
            item => new TavernWorldTimedFact(stickyActive.Contains(item.Key), cooldownActive.Contains(item.Key), count < item.Delay)));
        Check();

        void Inspect(Dictionary<TavernWorldEntryKey, TavernWorldTimedEffect> effects, bool isSticky, HashSet<TavernWorldEntryKey> active)
        {
            foreach (var (key, effect) in effects.ToArray())
            {
                Check();
                if (count <= effect.Start && !effect.Protected) { effects.Remove(key); continue; }
                if (!hashes.TryGetValue(effect.Fingerprint, out var entry))
                {
                    if (count >= effect.End) effects.Remove(key);
                    continue;
                }
                if ((isSticky ? entry.Sticky : entry.Cooldown) == 0) { effects.Remove(key); continue; }
                if (count >= effect.End)
                {
                    effects.Remove(key);
                    if (isSticky && entry.Cooldown > 0)
                    {
                        cooldown[entry.Key] = Effect(entry, entry.Cooldown, true);
                        cooldownActive.Add(entry.Key);
                    }
                    continue;
                }
                active.Add(entry.Key);
            }
        }
    }

    public static TavernWorldTimedEffects Create(TavernContextSource source, CancellationToken token, bool dryRun = false)
    {
        token.ThrowIfCancellationRequested();
        var elapsed = Stopwatch.StartNew();
        var context = source.WorldBooks ?? new([], []);
        var settings = context.ScanSettings ?? TavernWorldScanSettingsService.Empty;
        var sorted = TavernWorldSourceOrder.Entries(context, settings.Draft.InsertionStrategy);
        if (sorted.Length > MaximumEntries) throw Limit();
        var indexes = context.Books.ToDictionary(book => book.Id, book => book.Draft.Entries!
            .Select((entry, index) => (entry.Uid, Index: index)).ToDictionary(item => item.Uid, item => item.Index));
        var configured = new List<TavernWorldTimedEntry>(sorted.Length); long bytes = 0;
        foreach (var item in sorted)
        {
            token.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(2)) throw Limit();
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Book = item.Book.Id,
                item.Book.Draft.Name,
                Entry = TavernWorldBookJson.ExportEntry(item.Entry, indexes[item.Book.Id][item.Entry.Uid])
            });
            bytes = checked(bytes + data.Length);
            if (bytes > TavernContext.MaximumBytes) throw Limit();
            // Canonical property order prevents jsonb's object ordering from changing an effect.
            using var document = JsonDocument.Parse(data);
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output)) Write(document.RootElement, writer, token);
            var fingerprint = Convert.ToHexStringLower(SHA256.HashData(output.GetBuffer().AsSpan(0, checked((int)output.Length))));
            configured.Add(new(new(item.Book.Id, item.Entry.Uid), fingerprint,
                Duration(item.Entry.Source, "sticky"), Duration(item.Entry.Source, "cooldown"), Duration(item.Entry.Source, "delay")));
        }
        var snapshot = source.TimedWorld ?? TavernWorldTimedSnapshot.Empty;
        Validate(snapshot.State, token);
        if (snapshot.Version < 0 || snapshot.Version == 0 && (snapshot.State.Sticky.Length > 0 || snapshot.State.Cooldown.Length > 0)) throw Invalid();
        return new(source.Messages.Length, configured.ToArray(), snapshot.State, token, dryRun);
    }

    public TavernWorldTimedState Complete(IEnumerable<TavernWorldEntryKey> activated)
    {
        Check();
        var selected = new HashSet<TavernWorldEntryKey>();
        foreach (var key in activated)
        {
            Check();
            if (!entries.ContainsKey(key) || !selected.Add(key)) throw Invalid();
        }
        if (dryRun) return Copy(original);
        var nextSticky = new Dictionary<TavernWorldEntryKey, TavernWorldTimedEffect>(sticky);
        var nextCooldown = new Dictionary<TavernWorldEntryKey, TavernWorldTimedEffect>(cooldown);
        foreach (var key in selected)
        {
            var entry = entries[key];
            if (entry.Sticky > 0) nextSticky.TryAdd(key, Effect(entry, entry.Sticky, false));
            if (entry.Cooldown > 0) nextCooldown.TryAdd(key, Effect(entry, entry.Cooldown, false));
        }
        var result = new TavernWorldTimedState(nextSticky.Values.ToArray(), nextCooldown.Values.ToArray());
        Validate(result, token); Check(); return result;
    }

    public static void Validate(TavernWorldTimedState state, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (state is null || state.Sticky is null || state.Cooldown is null ||
            (long)state.Sticky.Length + state.Cooldown.Length > MaximumEffects) throw Invalid();
        foreach (var effects in new[] { state.Sticky, state.Cooldown })
        {
            var keys = new HashSet<TavernWorldEntryKey>();
            foreach (var effect in effects)
            {
                token.ThrowIfCancellationRequested();
                if (effect is null || !KeyValid(effect.Key) || !HashValid(effect.Fingerprint) || effect.Start is < 0 or > MaximumMessageCount ||
                    effect.End <= effect.Start || effect.End > (long)effect.Start + 1000000 || !keys.Add(effect.Key)) throw Invalid();
            }
        }
        if (JsonSerializer.SerializeToUtf8Bytes(state).Length > MaximumStateBytes) throw Limit();
    }

    private TavernWorldTimedEffect Effect(TavernWorldTimedEntry entry, int duration, bool protect) =>
        new(entry.Key, entry.Fingerprint, count, checked(count + duration), protect);
    private static TavernWorldTimedState Copy(TavernWorldTimedState state) => new([.. state.Sticky], [.. state.Cooldown]);
    private static bool KeyValid(TavernWorldEntryKey key) => key.BookId != Guid.Empty && key.Uid >= 0;
    private static bool HashValid(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static int Duration(JsonElement? source, string name)
    {
        if (source is null) return 0;
        if (source.Value.ValueKind != JsonValueKind.Object) throw Invalid();
        if (!source.Value.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.False) return 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count is >= 0 and <= 1000000 ? count : throw Invalid();
    }
    private static void Write(JsonElement value, Utf8JsonWriter writer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
            { writer.WritePropertyName(property.Name); Write(property.Value, writer, token); }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        { writer.WriteStartArray(); foreach (var child in value.EnumerateArray()) Write(child, writer, token); writer.WriteEndArray(); }
        else value.WriteTo(writer);
    }
    private void Check() { token.ThrowIfCancellationRequested(); if (elapsed.Elapsed > TimeSpan.FromSeconds(2)) throw Limit(); }
    private static ArgumentException Invalid() => new("TAVERN_WORLD_TIMED_INVALID");
    private static InvalidOperationException Limit() => new("TAVERN_WORLD_TIMED_LIMIT");
}
