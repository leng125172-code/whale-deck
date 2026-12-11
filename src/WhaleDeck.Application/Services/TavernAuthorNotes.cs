using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernAuthorNoteSettings(long Version, TavernAuthorNoteDraft Draft, bool AllowWorldScan = false);
public sealed record SaveTavernAuthorNoteSettings(long ExpectedVersion, TavernAuthorNoteDraft? Draft, bool AllowWorldScan = false);
public sealed record TavernChatAuthorNote(Guid ConversationId, long ConversationVersion, TavernAuthorNoteDraft Draft);
public sealed record SaveTavernChatAuthorNote(long ExpectedVersion, TavernAuthorNoteDraft? Draft);

public interface ITavernAuthorNoteRepository
{
    Task<TavernAuthorNoteSettings> ReadAsync(string owner, CancellationToken token);
    Task<TavernAuthorNoteSettings> SaveAsync(TerminalActor actor, SaveTavernAuthorNoteSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernChatAuthorNote> ReadChatAsync(string owner, Guid conversation, long version, CancellationToken token);
    Task<TavernChatAuthorNote> SaveChatAsync(TerminalActor actor, Guid conversation, SaveTavernChatAuthorNote command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernCharacterAuthorNoteSettings> ReadCharacterAsync(string owner, Guid character, CancellationToken token);
    Task<TavernCharacterAuthorNoteSettings> SaveCharacterAsync(TerminalActor actor, Guid character,
        SaveTavernCharacterAuthorNote command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed partial class TavernAuthorNotes(TavernCharacters access, ITavernAuthorNoteRepository repository, TimeProvider clock)
{
    public static TavernAuthorNoteSettings Empty => new(0, new());

    public async Task<TavernAuthorNoteSettings> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernAuthorNoteSettings> SaveAsync(TerminalActor actor, SaveTavernAuthorNoteSettings command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion is < 0 or long.MaxValue || command.Draft is null) throw Invalid();
        TavernAuthorNoteRules.Validate(command.Draft);
        return await repository.SaveAsync(actor, command, clock.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
    }

    public async Task<TavernChatAuthorNote> ReadChatAsync(TerminalActor actor, Guid conversation, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        ValidateChat(conversation, version);
        var result = await repository.ReadChatAsync(actor.Subject, conversation, version, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernChatAuthorNote> SaveChatAsync(TerminalActor actor, Guid conversation,
        SaveTavernChatAuthorNote command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        ValidateChat(conversation, command.ExpectedVersion);
        if (command.Draft is null) throw Invalid();
        TavernAuthorNoteRules.Validate(command.Draft);
        return await repository.SaveChatAsync(actor, conversation, command, clock.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
    }

    private static void ValidateChat(Guid id, long version)
    {
        if (id == Guid.Empty || version is < 1 or long.MaxValue) throw Invalid();
    }

    private static ArgumentException Invalid() => new("TAVERN_AUTHOR_NOTE_INVALID");
}
