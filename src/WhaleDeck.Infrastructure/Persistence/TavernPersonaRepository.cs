using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernPersonaRepository(PlatformDbContext db) : ITavernPersonaRepository
{
    public Task<TavernPersonaSettings> ReadAsync(string owner, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var record = await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token);
            var result = record is null ? TavernPersonas.Empty : await ViewAsync(record, token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<byte[]?> ReadAvatarAsync(string owner, Guid id, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<byte[]?>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var record = await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token);
            RequirePersona(record, id);
            var image = await db.TavernPersonaAvatars.AsNoTracking()
                .Where(row => row.OwnerSubject == owner && row.PersonaId == id).Select(row => row.Image).SingleOrDefaultAsync(token);
            await transaction.CommitAsync(token);
            return image;
        }, token);

    public Task<TavernPersonaSettings> SaveAsync(TerminalActor actor, SaveTavernPersonas command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        SaveCoreAsync(actor, command, now, authorize, false, null, null, token);

    public Task<TavernPersonaSettings> RestoreAsync(TerminalActor actor, SaveTavernPersonas command,
        TavernPersonaWorldBookReference[]? references, TavernPersonaWorldBookBinding[]? expectedBindings,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        SaveCoreAsync(actor, command, now, authorize, true, references, expectedBindings, token);

    private Task<TavernPersonaSettings> SaveCoreAsync(TerminalActor actor, SaveTavernPersonas command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, bool restoring,
        TavernPersonaWorldBookReference[]? references, TavernPersonaWorldBookBinding[]? expectedBindings, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            if (references is not null) await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var record = await LockSettingsAsync(actor.Subject, token);
            if ((record?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            var previous = record?.View().Draft ?? TavernPersonas.Empty.Draft;
            if (references is not null)
                await RestoreWorldBooksAsync(actor.Subject, previous, references, expectedBindings!, token);
            var draft = TavernPersonaBindings.Merge(command.Draft!, previous);
            draft = await ValidateConnectionsAsync(actor.Subject, draft, previous, restoring, token);
            TavernPersonas.Validate(draft);
            TavernConversationRecord? chat = null;
            if (command.ConversationId is { } chatId)
            {
                chat = await LockChatAsync(actor.Subject, chatId, token);
                CheckChatVersion(chat, command.ConversationVersion!.Value);
                var selected = draft.ActiveId ?? draft.DefaultId;
                var target = draft.AutoLock == true && selected.HasValue ? selected : chat.PersonaId;
                if (target.HasValue && !draft.Personas!.Any(item => item.Id == target)) target = null;
                ChangeChat(chat, target, now);
            }
            if (record is null)
            {
                record = new() { OwnerSubject = actor.Subject, SettingsJson = "{}" };
                db.TavernPersonaSettings.Add(record);
            }
            record.SettingsJson = JsonSerializer.Serialize(draft);
            record.Version = checked(command.ExpectedVersion + 1);
            Audit(actor, restoring ? "restore" : "save", "settings", now);
            await SaveChangesAsync(token);
            var ids = draft.Personas!.Select(item => item.Id).ToArray();
            await db.TavernConversations.Where(row => row.OwnerSubject == actor.Subject && row.PersonaId.HasValue && !ids.Contains(row.PersonaId.Value))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.PersonaId, (Guid?)null)
                    .SetProperty(row => row.Version, row => row.Version + 1).SetProperty(row => row.UpdatedAtUtc, now), token);
            await db.TavernPersonaAvatars.Where(row => row.OwnerSubject == actor.Subject && !ids.Contains(row.PersonaId))
                .ExecuteDeleteAsync(token);
            await db.TavernWorldBookBindings.Where(row => row.OwnerSubject == actor.Subject && row.Scope == "persona" && !ids.Contains(row.TargetId) && row.BookIds != "[]")
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.BookIds, "[]").SetProperty(row => row.Version, row => row.Version + 1), token);
            var result = await ViewAsync(record, token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<TavernPersonaSettings> SaveAvatarAsync(TerminalActor actor, Guid id, long version, byte[]? image,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await LockSettingsAsync(actor.Subject, token);
            RequirePersona(record, id);
            if (record!.Version != version) throw Changed();
            var avatar = await db.TavernPersonaAvatars.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.PersonaId == id, token);
            if (image is null)
            {
                if (avatar is not null) db.TavernPersonaAvatars.Remove(avatar);
            }
            else if (avatar is not null) avatar.Image = image;
            else db.TavernPersonaAvatars.Add(new() { OwnerSubject = actor.Subject, PersonaId = id, Image = image });
            record.Version = checked(version + 1);
            Audit(actor, image is null ? "avatar-remove" : "avatar-replace", id.ToString("D"), now);
            await SaveChangesAsync(token);
            var result = await ViewAsync(record, token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    private async Task<TavernPersonaSettings> ViewAsync(TavernPersonaSettingsRecord record, CancellationToken token)
    {
        var result = record.View();
        var ids = result.Draft.Personas!.Select(item => item.Id).ToArray();
        var avatars = await db.TavernPersonaAvatars.AsNoTracking()
            .Where(row => row.OwnerSubject == record.OwnerSubject && ids.Contains(row.PersonaId))
            .OrderBy(row => row.PersonaId).Select(row => row.PersonaId).ToArrayAsync(token);
        var characters = result.Draft.CharacterConnections!.Select(item => item.CharacterId).Distinct().ToArray();
        var names = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == record.OwnerSubject && !row.Deleted && characters.Contains(row.Id))
            .Select(row => new TavernPersonaCharacterName(row.Id, row.Name)).ToArrayAsync(token);
        return result with
        {
            AvatarIds = avatars,
            CharacterNames = names,
            WorldBookBindings = await ReadWorldBookBindingsAsync(record.OwnerSubject, result.Draft, token)
        };
    }

    private static void RequirePersona(TavernPersonaSettingsRecord? record, Guid id)
    {
        if (record is null || !record.View().Draft.Personas!.Any(item => item.Id == id))
            throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
    }

    private async Task SaveChangesAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error) { throw Changed(error); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_persona_settings" or "PK_tavern_persona_avatars" })
        { throw Changed(error); }
    }

    private void Audit(TerminalActor actor, string action, string target, DateTimeOffset now) => db.AuditEvents.Add(new()
    {
        ActorSubject = actor.Subject,
        Action = "tavern.persona." + action,
        TargetType = action is "enter" or "chat-bind" ? "tavern-conversation" : "tavern-persona",
        TargetId = target,
        TraceId = actor.TraceId,
        SourceIp = actor.SourceIp,
        OccurredAtUtc = now
    });

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_PERSONA_CHANGED", inner);
}
