using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository(PlatformDbContext db) : ITavernConversationRepository
{
    private const int MessagePageSize = 30;

    private sealed record CharacterOpening(string Name, string Greeting, string[] AlternateGreetings);

    public Task<byte[]> ExportTextAsync(string owner, Guid id, long version, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<byte[]>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var conversation = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token)
                ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
            CheckVersion(conversation, version);
            using var output = new MemoryStream();
            Write(conversation.Title + "\n\n");
            var messages = MessageSnapshots(owner, id, includedOnly: false);
            await foreach (var message in messages.AsAsyncEnumerable().WithCancellation(token))
            {
                var name = message.Speaker == "user"
                    ? (TavernChatJsonl.DisplayName(message.Name) ?? "我")
                    : conversation.CharacterName;
                Write(name + "\n" + message.Text + "\n\n");
            }
            await transaction.CommitAsync(token);
            return output.ToArray();

            void Write(string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                if (output.Length + bytes.Length > TavernConversations.TextExportLimit)
                    throw new ArgumentException("TAVERN_CHAT_EXPORT_TOO_LARGE");
                output.Write(bytes);
            }
        }, token);

    public async Task<TavernConversationPage> ListAsync(string owner, Guid? character, int offset, int take,
        CancellationToken token)
    {
        var rows = Conversations(owner).AsNoTracking();
        if (character is { } id) rows = rows.Where(row => row.CharacterId == id);
        var page = await rows.OrderByDescending(row => row.UpdatedAtUtc).ThenBy(row => row.Id)
            .Skip(offset).Take(take + 1).ToArrayAsync(token);
        return new(page.Take(take).Select(row => row.View()).ToArray(), page.Length > take ? offset + take : null);
    }

    public Task<TavernConversationDetail?> ReadAsync(string owner, Guid id, long? before, long? version,
        CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernConversationDetail?>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var conversation = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);
            if (conversation is null) return null;
            if (version is { } expected) CheckVersion(conversation, expected);
            var rows = Messages(owner, id).AsNoTracking().Where(row => !row.Deleted);
            if (before is { } cutoff) rows = rows.Where(row => row.Position < cutoff);
            var page = await rows.OrderByDescending(row => row.Position).Take(MessagePageSize + 1).ToArrayAsync(token);
            bool? parentAvailable = conversation.ParentId is { } parent
                ? await Conversations(owner).AnyAsync(row => row.Id == parent, token)
                : null;
            await transaction.CommitAsync(token);
            var messages = page.Take(MessagePageSize).Reverse().Select(row => row.View()).ToArray();
            return new(conversation.View(), messages, page.Length > MessagePageSize ? messages[0].Position : null, parentAvailable);
        }, token);

    public Task<TavernConversation> CreateAsync(TerminalActor actor, Guid id, Guid character, string title,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var existing = await db.TavernConversations.AsNoTracking()
                .SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.Id == id, token);
            if (existing is not null)
            {
                if (!existing.Deleted && existing.ParentId is null && existing.CharacterId == character && existing.Title == title)
                    return existing.View();
                throw new InvalidOperationException("TAVERN_CHAT_ID_USED");
            }

            var personas = await ReadPersonaForWriteAsync(actor.Subject, token);
            var noteDefaults = await TavernAuthorNoteRepository.DefaultsAsync(db, actor.Subject, token);
            var openings = await db.Database.SqlQuery<CharacterOpening>($"""
                SELECT name AS "Name", greeting AS "Greeting", alternate_greetings AS "AlternateGreetings"
                FROM tavern_characters
                WHERE owner_subject = {actor.Subject} AND id = {character} AND NOT deleted
                FOR SHARE
                """).ToArrayAsync(token);
            var opening = openings.SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var conversation = new TavernConversationRecord
            {
                OwnerSubject = actor.Subject,
                Id = id,
                MacroOriginId = id,
                HeaderJson = TavernAuthorNoteMetadata.FreezeDefaults(null, noteDefaults.Draft, token),
                CharacterId = character,
                CharacterName = opening.Name,
                Title = title,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                LastActivityAtUtc = now
            };
            AutoLockPersona(conversation, personas);
            db.TavernConversations.Add(conversation);
            if (!string.IsNullOrWhiteSpace(opening.Greeting) || opening.AlternateGreetings.Any(value => !string.IsNullOrWhiteSpace(value)))
            {
                var greeting = NewMessage(conversation, Guid.NewGuid(), 1, "character", opening.Greeting, now);
                greeting.SourceJson = TavernChatSwipes.GreetingSource(opening.Greeting, opening.AlternateGreetings, opening.Name, now);
                db.TavernMessages.Add(greeting);
            }
            Audit(actor, id, "create", now);
            await SaveAsync(token);
            return conversation.View();
        }, authorize, token);

    public Task<TavernConversation> CreateBranchAsync(TerminalActor actor, Guid id, TavernConversationOrigin origin,
        long expectedVersion, string title, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var existing = await db.TavernConversations.AsNoTracking()
                .SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.Id == id, token);
            if (existing is not null)
            {
                if (!existing.Deleted && existing.Origin() == origin && existing.ParentVersion == expectedVersion && existing.Title == title)
                    return existing.View();
                throw new InvalidOperationException("TAVERN_CHAT_ID_USED");
            }

            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            await ReadPersonaForWriteAsync(actor.Subject, token);
            // Keep the verified transcript stable against versioned writes until the new archive commits.
            var parents = await db.TavernConversations.FromSqlInterpolated($"""
                SELECT *
                FROM tavern_conversations
                WHERE owner_subject = {actor.Subject} AND id = {origin.ParentId} AND NOT deleted
                FOR SHARE
                """).AsNoTracking().ToArrayAsync(token);
            var parent = parents.SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
            CheckVersion(parent, expectedVersion);
            var cutoff = await FindMessageAsync(actor.Subject, parent.Id, origin.MessageId, token);
            var branch = new TavernConversationRecord
            {
                OwnerSubject = actor.Subject,
                Id = id,
                CharacterId = parent.CharacterId,
                CharacterName = parent.CharacterName,
                PersonaId = parent.PersonaId,
                ParentId = parent.Id,
                ParentMessageId = cutoff.Id,
                ParentVersion = expectedVersion,
                BranchKind = origin.Kind,
                MacroOriginId = parent.MacroOriginId,
                HeaderJson = parent.HeaderJson,
                Title = title,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                LastActivityAtUtc = now
            };
            db.TavernConversations.Add(branch);
            Audit(actor, id, $"create-{origin.Kind}", now);
            await SaveAsync(token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tavern_messages
                    (owner_subject, conversation_id, id, position, speaker, text, excluded, deleted, created_at_utc, updated_at_utc, source_json, identity_json)
                SELECT owner_subject, {id}, gen_random_uuid(), row_number() OVER (ORDER BY position, id),
                    speaker, text, excluded, false, created_at_utc, updated_at_utc, source_json, identity_json
                FROM tavern_messages
                WHERE owner_subject = {actor.Subject} AND conversation_id = {parent.Id}
                    AND NOT deleted AND position <= {cutoff.Position}
                """, token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tavern_worldbook_bindings (owner_subject, scope, target_id, version, book_ids)
                SELECT owner_subject, scope, {id}, 1, book_ids FROM tavern_worldbook_bindings
                WHERE owner_subject = {actor.Subject} AND scope = 'chat' AND target_id = {parent.Id}
                """, token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tavern_world_timed_states (owner_subject, conversation_id, version, state_json, updated_at_utc)
                SELECT owner_subject, {id}, 1, state_json, {now} FROM tavern_world_timed_states
                WHERE owner_subject = {actor.Subject} AND conversation_id = {parent.Id}
                """, token);
            return branch.View();
        }, authorize, token);

    public Task<TavernConversation> RenameAsync(TerminalActor actor, Guid id, long version, string title,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            if (conversation.Title == title) return conversation.View();
            conversation.Title = title;
            return await CommitChangeAsync(actor, conversation, "rename", now, token);
        }, authorize, token);

    public Task DeleteAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            conversation.Deleted = true;
            conversation.Title = "";
            conversation.CharacterName = "";
            conversation.HeaderJson = null;
            conversation.PersonaId = null;
            await CommitChangeAsync(actor, conversation, "delete", now, token);
            await Messages(actor.Subject, id).ExecuteDeleteAsync(token);
            await TavernWorldBookBindingRepository.ClearTargetAsync(db, actor.Subject, "chat", id, token);
            await db.TavernWorldTimedStates.Where(row => row.OwnerSubject == actor.Subject && row.ConversationId == id).ExecuteDeleteAsync(token);
            return true;
        }, authorize, token);

    public Task<TavernConversation> AppendAsync(TerminalActor actor, Guid id, Guid message, long version, string text,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token, TavernPersonaSelection? persona = null) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            var existing = await Messages(actor.Subject, id).SingleOrDefaultAsync(row => row.Id == message, token);
            if (existing is not null)
            {
                var identity = existing.Identity();
                if (!existing.Deleted && existing.Speaker == "user" && existing.CopiedFromId is null && existing.Text == text &&
                    (persona is null || (identity is not null && identity.Id == persona.Id && identity.SettingsVersion == persona.SettingsVersion)))
                    return conversation.View();
                throw new InvalidOperationException("TAVERN_CHAT_ID_USED");
            }
            CheckVersion(conversation, version);
            var settings = await ReadPersonaForWriteAsync(actor.Subject, token);
            var selected = TavernPersonaBindings.Resolve(settings, conversation.View(), persona);
            var lastPosition = await Messages(actor.Subject, id).MaxAsync(row => (long?)row.Position, token) ?? 0;
            var row = NewMessage(conversation, message, checked(lastPosition + 1), "user", text, now);
            row.IdentityJson = JsonSerializer.Serialize(new TavernPersonaIdentity(selected?.Id, selected?.Name ?? "我", settings.Version));
            db.TavernMessages.Add(row);
            conversation.LastActivityAtUtc = now;
            var result = await CommitChangeAsync(actor, conversation, "append", now, token);
            return result;
        }, authorize, token);

    public Task<TavernConversation> SyncPersonaAsync(TerminalActor actor, Guid id, long version, TavernPersonaSelection persona,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            var settings = await ReadPersonaForWriteAsync(actor.Subject, token);
            var selected = TavernPersonas.Resolve(settings, persona)!;
            var identity = JsonSerializer.Serialize(new TavernPersonaIdentity(selected.Id, selected.Name!, settings.Version));
            var result = await CommitChangeAsync(actor, conversation, "sync-persona", now, token);
            await Messages(actor.Subject, id).Where(row => !row.Deleted && row.Speaker == "user")
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IdentityJson, identity)
                    .SetProperty(row => row.UpdatedAtUtc, now), token);
            return result;
        }, authorize, token);

    private static void AutoLockPersona(TavernConversationRecord chat, TavernPersonaSettings settings)
    {
        if (settings.Draft.AutoLock != true || chat.PersonaId.HasValue) return;
        var preference = TavernPersonaBindings.Prefer(settings.Draft, chat.View());
        if (preference.Choices.Length == 0) chat.PersonaId = preference.Id;
    }

    private async Task<TavernPersonaSettings> ReadPersonaForWriteAsync(string owner, CancellationToken token)
    {
        // Keep the selected name stable until the transcript write commits. Deleting a persona never erases snapshots.
        var rows = await db.TavernPersonaSettings.FromSqlInterpolated($"""
            SELECT * FROM tavern_persona_settings WHERE owner_subject = {owner} FOR SHARE
            """).AsNoTracking().ToArrayAsync(token);
        return rows.SingleOrDefault()?.View() ?? TavernPersonas.Empty;
    }

    public Task<TavernConversation> EditAsync(TerminalActor actor, Guid id, Guid message, long version, string text,
        bool excluded, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            var row = await FindMessageAsync(actor.Subject, id, message, token);
            if (row.Text == text && row.Excluded == excluded) return conversation.View();
            if (row.Text != text) row.SourceJson = TavernChatSwipes.Edit(row.SourceJson, row.Speaker, row.Text, text);
            row.Text = text;
            row.Excluded = excluded;
            row.UpdatedAtUtc = now;
            return await CommitChangeAsync(actor, conversation, "edit-message", now, token);
        }, authorize, token);

    public Task<TavernConversation> SelectSwipeAsync(TerminalActor actor, Guid id, Guid message, long version,
        int index, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            var row = await FindMessageAsync(actor.Subject, id, message, token);
            if (TavernChatSwipes.Describe(row.SourceJson, row.Speaker, row.Text)?.Selected == index)
                return conversation.View();
            var selection = TavernChatSwipes.Select(row.SourceJson, row.Speaker, row.Text, index);
            if (selection.Source == row.SourceJson && selection.Text == row.Text) return conversation.View();
            row.SourceJson = selection.Source;
            row.Text = selection.Text;
            row.UpdatedAtUtc = now;
            return await CommitChangeAsync(actor, conversation, "select-swipe", now, token);
        }, authorize, token);

    public Task<TavernConversation> CopyAsync(TerminalActor actor, Guid id, Guid source, Guid destination, long version,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            var rows = Messages(actor.Subject, id);
            var existing = await rows.SingleOrDefaultAsync(row => row.Id == destination, token);
            if (existing is not null)
            {
                if (!existing.Deleted && existing.CopiedFromId == source) return conversation.View();
                throw new InvalidOperationException("TAVERN_CHAT_ID_USED");
            }
            CheckVersion(conversation, version);
            var message = await FindMessageAsync(actor.Subject, id, source, token);
            var position = checked(message.Position + 1);
            var copy = NewMessage(conversation, destination, position, message.Speaker, message.Text, now, message.Excluded, source);
            copy.SourceJson = message.SourceJson;
            copy.IdentityJson = message.IdentityJson;
            db.TavernMessages.Add(copy);
            var result = await CommitChangeAsync(actor, conversation, "copy-message", now, token);
            await rows.Where(row => !row.Deleted && row.Id != destination && row.Position >= position)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Position, row => row.Position + 1), token);
            return result;
        }, authorize, token);

    public Task<TavernConversation> MoveAsync(TerminalActor actor, Guid id, Guid message, long version, bool earlier,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            CheckVersion(conversation, version);
            var row = await FindMessageAsync(actor.Subject, id, message, token);
            var others = Messages(actor.Subject, id).Where(item => !item.Deleted);
            var adjacent = earlier
                ? others.Where(item => item.Position < row.Position).OrderByDescending(item => item.Position)
                : others.Where(item => item.Position > row.Position).OrderBy(item => item.Position);
            var neighbor = await adjacent.FirstOrDefaultAsync(token);
            if (neighbor is null) return conversation.View();
            (row.Position, neighbor.Position) = (neighbor.Position, row.Position);
            return await CommitChangeAsync(actor, conversation, "move-message", now, token);
        }, authorize, token);

    public Task<TavernConversation> RemoveAsync(TerminalActor actor, Guid id, long version, Guid[] ids,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (ids is not { Length: > 0 and <= 100 }) throw new ArgumentException("TAVERN_CHAT_INVALID");
        var frozen = ids.ToArray();
        return WriteAsync(async () =>
        {
            var conversation = await FindAsync(actor.Subject, id, token);
            var rows = await Messages(actor.Subject, id).Where(row => frozen.Contains(row.Id)).ToArrayAsync(token);
            if (rows.Length != frozen.Length) throw new KeyNotFoundException("TAVERN_CHAT_MESSAGE_NOT_FOUND");
            if (rows.All(row => row.Deleted)) return conversation.View();
            CheckVersion(conversation, version);
            foreach (var row in rows.Where(row => !row.Deleted))
            {
                row.Text = "";
                row.SourceJson = null;
                row.IdentityJson = null;
                row.Excluded = true;
                row.Deleted = true;
                row.UpdatedAtUtc = now;
            }
            return await CommitChangeAsync(actor, conversation, "remove-messages", now, token);
        }, authorize, token);
    }

    // Extract only a bounded legacy name in PostgreSQL; never load swipe/archive payloads just to label history.
    private IQueryable<TavernContextMessage> MessageSnapshots(string owner, Guid id, bool includedOnly) =>
        db.Database.SqlQuery<TavernContextMessage>($"""
            SELECT id AS "Id", position AS "Position", speaker AS "Speaker", text AS "Text",
                CASE WHEN identity_json IS NOT NULL THEN identity_json->>'Name'
                     WHEN speaker = 'user' AND jsonb_typeof(source_json->'name') = 'string'
                          AND length(source_json->>'name') <= 120 THEN source_json->>'name'
                END AS "Name"
            FROM tavern_messages
            WHERE owner_subject = {owner} AND conversation_id = {id} AND NOT deleted
                AND (NOT {includedOnly} OR NOT excluded)
            """).OrderBy(row => row.Position).ThenBy(row => row.Id);

    private IQueryable<TavernConversationRecord> Conversations(string owner) =>
        db.TavernConversations.Where(row => row.OwnerSubject == owner && !row.Deleted);

    private IQueryable<TavernMessageRecord> Messages(string owner, Guid id) =>
        db.TavernMessages.Where(row => row.OwnerSubject == owner && row.ConversationId == id);

    private async Task<TavernConversationRecord> FindAsync(string owner, Guid id, CancellationToken token) =>
        await Conversations(owner).SingleOrDefaultAsync(row => row.Id == id, token)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");

    private async Task<TavernMessageRecord> FindMessageAsync(string owner, Guid id, Guid message, CancellationToken token) =>
        await Messages(owner, id).SingleOrDefaultAsync(row => row.Id == message && !row.Deleted, token)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_MESSAGE_NOT_FOUND");

    private static TavernMessageRecord NewMessage(TavernConversationRecord conversation, Guid id, long position,
        string speaker, string text, DateTimeOffset now, bool excluded = false, Guid? source = null) => new()
        {
            OwnerSubject = conversation.OwnerSubject,
            ConversationId = conversation.Id,
            Id = id,
            Position = position,
            Speaker = speaker,
            Text = text,
            Excluded = excluded,
            CopiedFromId = source,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

    private static void CheckVersion(TavernConversationRecord conversation, long version)
    {
        if (version is < 1 or long.MaxValue) throw new ArgumentException("TAVERN_CHAT_INVALID");
        if (conversation.Version != version) throw new InvalidOperationException("TAVERN_CHAT_VERSION_CHANGED");
    }

    private Task<T> WriteAsync<T>(Func<Task<T>> operation, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<T>(async _ =>
        {
            db.ChangeTracker.Clear();
            token.ThrowIfCancellationRequested();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var result = await operation();
            await authorize(token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return result;
        }, token);

    private async Task<TavernConversation> CommitChangeAsync(TerminalActor actor, TavernConversationRecord conversation,
        string action, DateTimeOffset now, CancellationToken token)
    {
        conversation.Version = checked(conversation.Version + 1);
        conversation.UpdatedAtUtc = now;
        Audit(actor, conversation.Id, action, now);
        await SaveAsync(token);
        return conversation.View();
    }

    private async Task SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_conversations" or "PK_tavern_messages" })
        {
            throw new InvalidOperationException("TAVERN_CHAT_ID_USED", error);
        }
    }

    private void Audit(TerminalActor actor, Guid id, string action, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject,
            Action = $"tavern.chat.{action}",
            TargetType = "tavern-conversation",
            TargetId = id.ToString("D"),
            TraceId = actor.TraceId,
            SourceIp = actor.SourceIp,
            OccurredAtUtc = now
        });
}
