using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldEntry(int Uid, string[]? Keys, string[]? SecondaryKeys, string? Title,
    string? Content, bool Enabled = true, bool Constant = false, bool Selective = true,
    int SelectiveLogic = 0, int Order = 100, int Position = 0, int Depth = 4, int Role = 0, JsonElement? Source = null);
public sealed record TavernWorldBookDraft(string? Name, string? Description, TavernWorldEntry[]? Entries, JsonElement? Source = null);
public sealed record TavernWorldBook(Guid Id, long Version, TavernWorldBookDraft Draft, DateTimeOffset UpdatedAtUtc);
public sealed record TavernWorldBookSummary(Guid Id, long Version, string Name, int Entries, DateTimeOffset UpdatedAtUtc);
public sealed record TavernWorldBookPage(TavernWorldBookSummary[] Items, int? NextOffset);
public sealed record SaveTavernWorldBook(long ExpectedVersion, TavernWorldBookDraft? Draft, TavernWorldFilterBinding[]? FilterBindings = null);

public interface ITavernWorldBookRepository
{
    Task<TavernWorldBookPage> ListAsync(string owner, string search, int offset, int take, CancellationToken token);
    Task<TavernWorldBook?> ReadAsync(string owner, Guid id, CancellationToken token);
    Task<TavernWorldTagReference[]> ResolveTagReferencesAsync(string owner, Guid[] ids, CancellationToken token);
    Task<TavernWorldCharacterReference[]> ResolveCharacterReferencesAsync(string owner, Guid[] ids, CancellationToken token);
    Task<TavernWorldBook> SaveAsync(TerminalActor actor, Guid id, SaveTavernWorldBook command, string action,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task DeleteAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernWorldBook> ExportAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernWorldBooks(TavernCharacters access, ITavernWorldBookRepository repository, TimeProvider time)
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumBooks = 64;
    public const int MaximumEntries = 2048;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public async Task<TavernWorldBookPage> ListAsync(TerminalActor actor, string? search, int offset, int take, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var query = Text(search ?? "", 120, false);
        if (offset < 0 || take is < 1 or > 100) throw Invalid();
        var result = await repository.ListAsync(actor.Subject, query, offset, take, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldBook> ReadAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, id, token) ?? throw new KeyNotFoundException("TAVERN_WORLDBOOK_NOT_FOUND");
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldBook> SaveAsync(TerminalActor actor, Guid id, SaveTavernWorldBook command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 0 || command.Draft is null) throw Invalid();
        TavernWorldBookJson.Write(command.Draft);
        command = command with { FilterBindings = TavernWorldFilters.NormalizeBindings(command.Draft, command.FilterBindings) };
        var result = await repository.SaveAsync(actor, id, command, "save", time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldTagReference[]> ResolveTagReferencesAsync(TerminalActor actor, Guid[] ids, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        CheckReferences(ids);
        var result = await repository.ResolveTagReferencesAsync(actor.Subject, ids, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldCharacterReference[]> ResolveCharacterReferencesAsync(TerminalActor actor, Guid[] ids, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        CheckReferences(ids);
        var result = await repository.ResolveCharacterReferencesAsync(actor.Subject, ids, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    private static void CheckReferences(Guid[] ids)
    {
        if (ids is not { Length: <= TavernWorldFilters.MaximumReferences } || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw TavernWorldFilters.Invalid();
    }

    public async Task<TavernWorldBook> ImportAsync(TerminalActor actor, Guid id, long version, string? name, Stream input, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 0) throw Invalid();
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + count > MaximumBytes) throw Limit();
            output.Write(buffer, 0, count);
        }
        var draft = TavernWorldBookJson.Read(output.ToArray(), name);
        // Expanded defaults and retained fields must fit the downloadable format
        // before an import can replace an existing saved book.
        TavernWorldBookJson.Write(draft);
        await access.RequireAccessAsync(actor, token);
        var result = await repository.SaveAsync(actor, id, new(version, draft), "import", time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<byte[]> ExportAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 1) throw Invalid();
        var book = await repository.ExportAsync(actor, id, version, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        var result = TavernWorldBookJson.Write(book.Draft);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 1) throw Invalid();
        await repository.DeleteAsync(actor, id, version, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
    }

    public static void Validate(TavernWorldBookDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name != draft.Name.Trim() || draft.Entries is not { Length: <= MaximumEntries } entries) throw Invalid();
        Text(draft.Name, 120, false); Text(draft.Description ?? "", 8000, true);
        var ids = new HashSet<int>();
        foreach (var entry in entries)
        {
            if (entry is null || entry.Uid < 0 || !ids.Add(entry.Uid) || entry.SelectiveLogic is < 0 or > 3 ||
                entry.Order is < -1000000 or > 1000000 || entry.Position is < 0 or > 7 || entry.Depth is < 0 or > 1000 || entry.Role is < 0 or > 2) throw Invalid();
            Keys(entry.Keys); Keys(entry.SecondaryKeys);
            Text(entry.Title ?? "", 100, false); Text(entry.Content ?? "", 16000, true);
            Source(entry.Source);
        }
        Source(draft.Source);
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(draft)) > MaximumBytes) throw Limit();
    }

    private static void Keys(string[]? keys)
    {
        if (keys is not { Length: <= 128 } || keys.Any(key => string.IsNullOrWhiteSpace(key)) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length) throw Invalid();
        foreach (var key in keys) Text(key, 1024, false);
    }

    private static void Source(JsonElement? source)
    {
        if (source is null) return;
        if (source.Value.ValueKind != JsonValueKind.Object) throw Invalid();
        TavernWorldBookJson.ValidateJson(source.Value, 0);
    }

    internal static string Text(string value, int maximum, bool multiline)
    {
        if (value.Length > maximum || value.Any(character => char.IsControl(character) && !(multiline && character is '\n' or '\r' or '\t'))) throw Invalid();
        try { StrictUtf8.GetByteCount(value); }
        catch (EncoderFallbackException) { throw Invalid(); }
        return value;
    }

    internal static ArgumentException Invalid() => new("TAVERN_WORLDBOOK_INVALID");
    internal static ArgumentException Limit() => new("TAVERN_WORLDBOOK_LIMIT");
}
