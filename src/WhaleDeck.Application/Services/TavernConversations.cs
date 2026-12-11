using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernConversation(Guid Id, Guid CharacterId, string CharacterName, string Title, long Version,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TavernConversationOrigin? Origin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? PersonaId = null);
public sealed record TavernConversationOrigin(Guid ParentId, Guid MessageId, string Kind);
public sealed record TavernConversationPage(TavernConversation[] Items, int? NextOffset);
public sealed record TavernChatMessage(Guid Id, long Position, string Speaker, string Text, bool Excluded,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TavernMessageSwipes? Swipes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TavernPersonaIdentity? Identity = null);
public sealed record TavernConversationDetail(TavernConversation Conversation, TavernChatMessage[] Messages, long? Before,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ParentAvailable = null);
public sealed record CreateTavernConversation(Guid CharacterId, string? Title);
public sealed record CreateTavernBranch(long ExpectedVersion, Guid MessageId, string? Title, string? Kind);
public sealed record RenameTavernConversation(long ExpectedVersion, string? Title);
public sealed record AppendTavernMessage(Guid Id, long ExpectedVersion, string? Text, TavernPersonaSelection? Persona = null);
public sealed record EditTavernMessage(long ExpectedVersion, string? Text, bool Excluded);
public sealed record SelectTavernSwipe(long ExpectedVersion, int Index);
public sealed record CopyTavernMessage(Guid Id, long ExpectedVersion);
public sealed record MoveTavernMessage(long ExpectedVersion, string? Direction);
public sealed record RemoveTavernMessages(long ExpectedVersion, Guid[]? Ids);

public interface ITavernConversationRepository
{
    Task<TavernContextSource?> ReadContextAsync(string owner, Guid id, long version, CancellationToken token, TavernPersonaSelection? selection = null);
    Task<byte[]> ExportJsonlAsync(string owner, Guid id, long version, CancellationToken token);
    Task<TavernConversation> ImportJsonlAsync(TerminalActor actor, Guid id, Guid character, TavernChatArchive archive,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<byte[]> ExportTextAsync(string owner, Guid id, long version, CancellationToken token);
    Task<TavernConversationPage> ListAsync(string owner, Guid? character, int offset, int take, CancellationToken token);
    Task<TavernConversationDetail?> ReadAsync(string owner, Guid id, long? before, long? version, CancellationToken token);
    Task<TavernConversation> CreateAsync(TerminalActor actor, Guid id, Guid character, string title,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> CreateBranchAsync(TerminalActor actor, Guid id, TavernConversationOrigin origin,
        long expectedVersion, string title, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> RenameAsync(TerminalActor actor, Guid id, long version, string title,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task DeleteAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> AppendAsync(TerminalActor actor, Guid id, Guid message, long version, string text,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token, TavernPersonaSelection? persona = null);
    Task<TavernConversation> SyncPersonaAsync(TerminalActor actor, Guid id, long version, TavernPersonaSelection persona,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> EditAsync(TerminalActor actor, Guid id, Guid message, long version, string text, bool excluded,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> SelectSwipeAsync(TerminalActor actor, Guid id, Guid message, long version, int index,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> CopyAsync(TerminalActor actor, Guid id, Guid source, Guid destination, long version,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> MoveAsync(TerminalActor actor, Guid id, Guid message, long version, bool earlier,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernConversation> RemoveAsync(TerminalActor actor, Guid id, long version, Guid[] ids,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernConversations(TavernCharacters access, ITavernConversationRepository repository, TimeProvider clock)
{
    public const int MessageLimit = 16000;
    public const int TitleLimit = 120;
    public const int TextExportLimit = 16 * 1024 * 1024;

    public async Task<byte[]> ExportJsonlAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(version);
        return await CurrentAsync(actor, repository.ExportJsonlAsync(actor.Subject, id, version, token), token);
    }

    public async Task<TavernConversation> ImportJsonlAsync(TerminalActor actor, Guid id, Guid character,
        Stream content, CancellationToken token, string sourceFormat = "jsonl", int? historyIndex = null)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || character == Guid.Empty) throw new ArgumentException("TAVERN_CHAT_INVALID");
        if (sourceFormat == "jsonl" && historyIndex.HasValue) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_INVALID");
        var archive = sourceFormat == "jsonl"
            ? await TavernChatJsonl.ReadAsync(content, Now(), token)
            : await TavernForeignChat.ReadAsync(content, sourceFormat, historyIndex, Now(), token);
        await access.RequireAccessAsync(actor, token);
        return await CurrentAsync(actor, repository.ImportJsonlAsync(actor, id, character, archive, Now(), Authorize(actor), token), token);
    }

    public async Task<byte[]> ExportTextAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(version);
        return await CurrentAsync(actor, repository.ExportTextAsync(actor.Subject, id, version, token), token);
    }

    public async Task<TavernConversationPage> ListAsync(TerminalActor actor, Guid? character, int offset, int take,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty || offset is < 0 or > int.MaxValue - 100 || take is < 1 or > 100)
            throw new ArgumentException("TAVERN_CHAT_PAGE_INVALID");
        return await CurrentAsync(actor, repository.ListAsync(actor.Subject, character, offset, take, token), token);
    }

    public async Task<TavernConversationDetail> ReadAsync(TerminalActor actor, Guid id, long? before, long? version,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (before <= 0 || version <= 0 || (before.HasValue != version.HasValue))
            throw new ArgumentException("TAVERN_CHAT_PAGE_INVALID");
        return await CurrentAsync(actor, repository.ReadAsync(actor.Subject, id, before, version, token), token)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
    }

    public async Task<TavernConversation> CreateAsync(TerminalActor actor, Guid id, CreateTavernConversation command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.CharacterId == Guid.Empty) throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.CreateAsync(actor, id, command.CharacterId, Title(command.Title), Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> CreateBranchAsync(TerminalActor actor, Guid parent, Guid id,
        CreateTavernBranch command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (parent == Guid.Empty || id == Guid.Empty || id == parent || command.MessageId == Guid.Empty ||
            command.Kind is not ("branch" or "checkpoint"))
            throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.CreateBranchAsync(actor, id, new(parent, command.MessageId, command.Kind),
            command.ExpectedVersion, Title(command.Title), Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> RenameAsync(TerminalActor actor, Guid id, RenameTavernConversation command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        return await CurrentAsync(actor, repository.RenameAsync(actor, id, command.ExpectedVersion, Title(command.Title), Now(), Authorize(actor), token), token);
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(version);
        await repository.DeleteAsync(actor, id, version, Now(), Authorize(actor), token);
        await access.RequireAccessAsync(actor, token);
    }

    public async Task<TavernConversation> AppendAsync(TerminalActor actor, Guid id, AppendTavernMessage command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Id == Guid.Empty) throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.AppendAsync(actor, id, command.Id, command.ExpectedVersion, MessageText(command.Text),
            Now(), Authorize(actor), token, command.Persona), token);
    }

    public async Task<TavernConversation> SyncPersonaAsync(TerminalActor actor, Guid id, SyncTavernPersona command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Persona?.Id is null || command.Persona.Id == Guid.Empty) throw new ArgumentException("TAVERN_PERSONA_INVALID");
        return await CurrentAsync(actor, repository.SyncPersonaAsync(actor, id, command.ExpectedVersion, command.Persona, Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> EditAsync(TerminalActor actor, Guid id, Guid message, EditTavernMessage command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        return await CurrentAsync(actor, repository.EditAsync(actor, id, message, command.ExpectedVersion, MessageText(command.Text, allowEmpty: true), command.Excluded,
            Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> CopyAsync(TerminalActor actor, Guid id, Guid message, CopyTavernMessage command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Id == Guid.Empty || command.Id == message) throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.CopyAsync(actor, id, message, command.Id, command.ExpectedVersion, Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> SelectSwipeAsync(TerminalActor actor, Guid id, Guid message,
        SelectTavernSwipe command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Index is < 0 or >= TavernChatSwipes.MaximumCandidates)
            throw new ArgumentException("TAVERN_CHAT_SWIPE_INVALID");
        return await CurrentAsync(actor, repository.SelectSwipeAsync(actor, id, message, command.ExpectedVersion, command.Index, Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> MoveAsync(TerminalActor actor, Guid id, Guid message, MoveTavernMessage command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Direction is not ("up" or "down")) throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.MoveAsync(actor, id, message, command.ExpectedVersion, command.Direction == "up",
            Now(), Authorize(actor), token), token);
    }

    public async Task<TavernConversation> RemoveAsync(TerminalActor actor, Guid id, RemoveTavernMessages command,
        CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        RequireVersion(command.ExpectedVersion);
        if (command.Ids is not { Length: > 0 and <= 100 }) throw new ArgumentException("TAVERN_CHAT_INVALID");
        var ids = command.Ids.ToArray();
        if (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length) throw new ArgumentException("TAVERN_CHAT_INVALID");
        return await CurrentAsync(actor, repository.RemoveAsync(actor, id, command.ExpectedVersion, ids, Now(), Authorize(actor), token), token);
    }

    private Func<CancellationToken, Task> Authorize(TerminalActor actor) => current => access.RequireAccessAsync(actor, current);

    private async Task<T> CurrentAsync<T>(TerminalActor actor, Task<T> pending, CancellationToken token)
    {
        var result = await pending;
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    private DateTimeOffset Now()
    {
        var utc = clock.GetUtcNow();
        // PostgreSQL stores timestamps at microsecond precision.
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private static void RequireVersion(long version)
    {
        if (version is < 1 or long.MaxValue) throw new ArgumentException("TAVERN_CHAT_INVALID");
    }

    private static string Title(string? value)
    {
        var title = value?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > TitleLimit || title.Any(char.IsControl))
            throw new ArgumentException("TAVERN_CHAT_TITLE_INVALID");
        return title;
    }

    private static string MessageText(string? value, bool allowEmpty = false)
    {
        if (value is null || (!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > MessageLimit ||
            value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ArgumentException("TAVERN_CHAT_TEXT_INVALID");
        return value;
    }
}
