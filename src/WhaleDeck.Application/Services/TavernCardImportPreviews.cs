using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPreviewTag(string Name, bool Exists);
public sealed record TavernCardImportPreview(Guid PreviewId, string Name, DateTimeOffset ExpiresAtUtc, bool ReplacesExisting,
    TavernPreviewTag[] Tags);
public sealed record TavernCardImportResult(TavernCharacter? Character, TavernCardImportPreview? Preview);
public sealed record ConfirmTavernCardImport([property: JsonRequired] string[] Tags);

internal sealed record PreparedTavernCard(Guid CharacterId, long ExpectedVersion, TavernCharacterDraft Draft,
    TavernCardContent Content, string[] EligibleTags)
{
    internal long BudgetBytes => 512 * 1024L + (Content.SourceJson?.Length ?? 0) * 2L +
        (Content.Image?.Length ?? 0) + (Content.AssetArchive?.Length ?? 0) +
        EligibleTags.Sum(tag => 64L + tag.Length * 2L);
}

public sealed class TavernCardImportPreviews : IDisposable
{
    private const int MaximumPending = 24;
    private const long MaximumBytes = 96L * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private bool _disposed;

    private sealed record Entry(string Subject, string LoginBinding, DateTimeOffset Expires, PreparedTavernCard Card);

    public TavernCardImportPreviews(TimeProvider clock)
    {
        _clock = clock;
        _timer = clock.CreateTimer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    internal (Guid Id, DateTimeOffset Expires) Add(TerminalActor actor, PreparedTavernCard card)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = _clock.GetUtcNow();
            RemoveExpired(now);
            if (_entries.Count >= MaximumPending || _entries.Values.Sum(entry => entry.Card.BudgetBytes) + card.BudgetBytes > MaximumBytes)
                throw new InvalidOperationException("TAVERN_CARD_PREVIEW_CAPACITY");
            var id = Guid.NewGuid();
            var expires = now + Lifetime;
            _entries.Add(id, new(actor.Subject, actor.LoginBinding, expires, card));
            return (id, expires);
        }
    }

    internal PreparedTavernCard Read(TerminalActor actor, Guid characterId, Guid previewId)
    {
        lock (_gate)
        {
            RemoveExpired(_clock.GetUtcNow());
            if (!_entries.TryGetValue(previewId, out var entry) || !Owns(entry, actor, characterId))
                throw new KeyNotFoundException("TAVERN_CARD_PREVIEW_NOT_FOUND");
            return entry.Card;
        }
    }

    internal void Remove(TerminalActor actor, Guid characterId, Guid previewId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(previewId, out var entry) && Owns(entry, actor, characterId))
                _entries.Remove(previewId);
        }
    }

    private static bool Owns(Entry entry, TerminalActor actor, Guid characterId) =>
        entry.Subject == actor.Subject && entry.LoginBinding == actor.LoginBinding && entry.Card.CharacterId == characterId;

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var key in _entries.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
            _entries.Remove(key);
    }

    private void Sweep()
    {
        lock (_gate)
            RemoveExpired(_clock.GetUtcNow());
    }

    public void Dispose()
    {
        _timer.Dispose();
        lock (_gate)
        {
            _disposed = true;
            _entries.Clear();
        }
    }
}
