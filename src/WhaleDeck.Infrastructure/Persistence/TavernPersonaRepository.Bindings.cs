using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernPersonaRepository
{
    public Task<TavernPersonaEntry> EnterAsync(TerminalActor actor, Guid id, EnterTavernPersona command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaEntry>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await LockSettingsAsync(actor.Subject, token);
            var settings = record?.View() ?? TavernPersonas.Empty;
            if (settings.Version != command.ExpectedVersion) throw Changed();
            var chat = await LockChatAsync(actor.Subject, id, token);
            var preference = TavernPersonaBindings.Prefer(settings.Draft, chat.View(), command.Choice);
            if (preference.Choices.Length == 0)
            {
                var changed = settings.Draft.ActiveId != preference.Id;
                if (record is not null && changed)
                {
                    record.SettingsJson = JsonSerializer.Serialize(settings.Draft with { ActiveId = preference.Id });
                    record.Version = checked(record.Version + 1);
                }
                var autoLock = settings.Draft.AutoLock == true && preference.Id.HasValue && chat.PersonaId != preference.Id;
                if (autoLock) ChangeChat(chat, preference.Id, now);
                if (changed || autoLock)
                {
                    Audit(actor, "enter", id.ToString("D"), now);
                    await SaveChangesAsync(token);
                }
            }
            var result = new TavernPersonaEntry(record is null ? TavernPersonas.Empty : await ViewAsync(record, token),
                chat.View(), preference.Id, preference.Reason, preference.Choices);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<TavernPersonaEntry> BindChatAsync(TerminalActor actor, Guid id, BindTavernChatPersona command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaEntry>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await LockSettingsAsync(actor.Subject, token);
            var settings = record?.View() ?? TavernPersonas.Empty;
            if (settings.Version != command.ExpectedVersion) throw Changed();
            if (command.PersonaId.HasValue && !settings.Draft.Personas!.Any(item => item.Id == command.PersonaId))
                throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
            var chat = await LockChatAsync(actor.Subject, id, token);
            CheckChatVersion(chat, command.ConversationVersion);
            if (chat.PersonaId != command.PersonaId)
            {
                ChangeChat(chat, command.PersonaId, now);
                Audit(actor, "chat-bind", id.ToString("D"), now);
                await SaveChangesAsync(token);
            }
            var result = new TavernPersonaEntry(record is null ? TavernPersonas.Empty : await ViewAsync(record, token),
                chat.View(), TavernPersonas.Resolve(settings)?.Id, "manual", []);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    private async Task<TavernPersonaSettingsRecord?> LockSettingsAsync(string owner, CancellationToken token) =>
        (await db.TavernPersonaSettings.FromSqlInterpolated($"""
            SELECT * FROM tavern_persona_settings WHERE owner_subject = {owner} FOR UPDATE
            """).ToArrayAsync(token)).SingleOrDefault();

    private async Task<TavernConversationRecord> LockChatAsync(string owner, Guid id, CancellationToken token) =>
        (await db.TavernConversations.FromSqlInterpolated($"""
            SELECT * FROM tavern_conversations WHERE owner_subject = {owner} AND id = {id} AND NOT deleted FOR UPDATE
            """).ToArrayAsync(token)).SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");

    private static void CheckChatVersion(TavernConversationRecord chat, long version)
    {
        if (chat.Version != version) throw new InvalidOperationException("TAVERN_CHAT_VERSION_CHANGED");
    }

    private static void ChangeChat(TavernConversationRecord chat, Guid? id, DateTimeOffset now)
    {
        if (chat.PersonaId == id) return;
        chat.PersonaId = id;
        chat.Version = checked(chat.Version + 1);
        chat.UpdatedAtUtc = now;
    }

    private async Task<TavernPersonaDraft> ValidateConnectionsAsync(string owner, TavernPersonaDraft draft,
        TavernPersonaDraft previous, bool restoring, CancellationToken token)
    {
        var connections = draft.CharacterConnections!;
        var ids = connections.Select(item => item.CharacterId).Distinct().ToArray();
        if (ids.Length == 0) return draft;
        var existing = (await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tavern_characters
            WHERE owner_subject = {owner} AND id = ANY({ids}) AND NOT deleted FOR SHARE
            """).ToArrayAsync(token)).ToHashSet();
        var former = (previous.CharacterConnections ?? []).Select(item => item.CharacterId).ToHashSet();
        if (!restoring && ids.Any(id => !existing.Contains(id) && !former.Contains(id)))
            throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        return draft with { CharacterConnections = connections.Where(item => existing.Contains(item.CharacterId)).ToArray() };
    }
}
