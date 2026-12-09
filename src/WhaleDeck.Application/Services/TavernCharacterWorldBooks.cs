using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernEmbeddedWorldBookPreview(Guid CharacterId, long CharacterVersion, long BindingVersion,
    Guid? PrimaryBookId, bool HasEmbeddedBook, string Name, int Entries);
public sealed record ExtractTavernCharacterWorldBook(long CharacterVersion, long BindingVersion, Guid BookId, string? Name);
public sealed record TavernExtractedWorldBook(Guid BookId, long BookVersion, long CharacterVersion, long BindingVersion, string Name, int Entries);

public interface ITavernCharacterWorldBookRepository
{
    Task<TavernEmbeddedWorldBookPreview> ReadAsync(string owner, Guid character, CancellationToken token);
    Task<TavernExtractedWorldBook> ExtractAsync(TerminalActor actor, Guid character, ExtractTavernCharacterWorldBook command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernCharacterWorldBooks(TavernCharacters access, ITavernCharacterWorldBookRepository repository, TimeProvider clock)
{
    public async Task<TavernEmbeddedWorldBookPreview> ReadAsync(TerminalActor actor, Guid character, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, character, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernExtractedWorldBook> ExtractAsync(TerminalActor actor, Guid character, ExtractTavernCharacterWorldBook command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty || command.CharacterVersion < 1 || command.BindingVersion < 0 || command.BookId == Guid.Empty ||
            string.IsNullOrWhiteSpace(command.Name) || command.Name != command.Name.Trim()) throw TavernWorldBooks.Invalid();
        TavernWorldBooks.Text(command.Name, 120, false);
        var result = await repository.ExtractAsync(actor, character, command, clock.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public static TavernEmbeddedWorldBookPreview Preview(Guid character, long version, long bindingVersion,
        Guid? primary, string roleName, string? source)
    {
        var embedded = TavernCharacterBook.Embedded(source);
        if (embedded is null) return new(character, version, bindingVersion, primary, false, "", 0);
        var name = roleName;
        if (embedded.Value.TryGetProperty("name", out var candidate) && candidate.ValueKind == JsonValueKind.String &&
            candidate.GetString()?.Trim() is { Length: > 0 and <= 120 } proposed)
            name = proposed;
        var draft = TavernCharacterBook.Read(embedded.Value, name);
        return new(character, version, bindingVersion, primary, true, name, draft.Entries!.Length);
    }
}
