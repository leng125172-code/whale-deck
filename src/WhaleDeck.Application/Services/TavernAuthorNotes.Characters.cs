using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernCharacterAuthorNoteSettings(Guid CharacterId, long CharacterVersion, long Version,
    TavernCharacterAuthorNote Draft);
public sealed record SaveTavernCharacterAuthorNote(long ExpectedVersion, long ExpectedCharacterVersion,
    TavernCharacterAuthorNote? Draft);

public sealed partial class TavernAuthorNotes
{
    public const int MaximumCharacterNotes = 256;
    public const int MaximumCharacterNoteBytes = 16 * 1024 * 1024;

    public async Task<TavernCharacterAuthorNoteSettings> ReadCharacterAsync(TerminalActor actor, Guid character, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty) throw Invalid();
        var result = await repository.ReadCharacterAsync(actor.Subject, character, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernCharacterAuthorNoteSettings> SaveCharacterAsync(TerminalActor actor, Guid character,
        SaveTavernCharacterAuthorNote command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty || command.ExpectedVersion is < 0 or long.MaxValue ||
            command.ExpectedCharacterVersion is < 1 or long.MaxValue || command.Draft is null) throw Invalid();
        TavernAuthorNoteRules.ValidateCharacter(command.Draft);
        return await repository.SaveCharacterAsync(actor, character, command, clock.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
    }
}
