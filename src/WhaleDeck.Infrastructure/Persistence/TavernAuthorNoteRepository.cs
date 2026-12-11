using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernAuthorNoteRepository(PlatformDbContext db) : ITavernAuthorNoteRepository
{
    public Task<TavernAuthorNoteSettings> ReadAsync(string owner, CancellationToken token) => DefaultsAsync(db, owner, token);

    internal static async Task<TavernAuthorNoteSettings> DefaultsAsync(PlatformDbContext db, string owner, CancellationToken token) =>
        (await db.TavernAuthorNoteSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernAuthorNotes.Empty;

    public Task<TavernAuthorNoteSettings> SaveAsync(TerminalActor actor, SaveTavernAuthorNoteSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernAuthorNoteSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.TavernAuthorNoteSettings.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject, token);
            if ((row?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            if (row is null)
            {
                row = new() { OwnerSubject = actor.Subject, NoteJson = "{}" };
                db.TavernAuthorNoteSettings.Add(row);
            }
            row.NoteJson = JsonSerializer.Serialize(command.Draft);
            row.AllowWorldScan = command.AllowWorldScan;
            row.Version = checked(command.ExpectedVersion + 1);
            Audit(actor, "tavern.author-note.defaults", "tavern-author-note", "defaults", now);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException error) { throw Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_author_note_settings" })
            { throw Changed(error); }
            await authorize(token);
            await transaction.CommitAsync(token);
            return row.View();
        }, token);

    public async Task<TavernChatAuthorNote> ReadChatAsync(string owner, Guid conversation, long version, CancellationToken token)
    {
        var row = await ReadChatRow(owner, conversation, version, token);
        // Existing unconfigured archives retain the original empty defaults. Only explicit
        // new/import operations freeze the owner's current default into their new header.
        return new(row.Id, row.Version, TavernAuthorNoteMetadata.Read(row.HeaderJson, token: token));
    }

    public Task<TavernChatAuthorNote> SaveChatAsync(TerminalActor actor, Guid conversation, SaveTavernChatAuthorNote command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernChatAuthorNote>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await ReadChatRow(actor.Subject, conversation, command.ExpectedVersion, token);
            var header = TavernAuthorNoteMetadata.Write(row.HeaderJson, command.Draft!, token);
            var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE tavern_conversations SET header_json=CAST({header} AS jsonb), version=version+1, updated_at_utc={now}
                WHERE owner_subject={actor.Subject} AND id={conversation} AND version={command.ExpectedVersion} AND NOT deleted
                """, token);
            if (count != 1) throw ChatChanged();
            Audit(actor, "tavern.author-note.chat", "tavern-conversation", conversation.ToString("D"), now);
            await db.SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return new(conversation, checked(command.ExpectedVersion + 1), command.Draft!);
        }, token);

    private async Task<AuthorNoteChatState> ReadChatRow(string owner, Guid id, long version, CancellationToken token)
    {
        var rows = await db.Database.SqlQuery<AuthorNoteChatState>($"""
            SELECT id AS "Id", version AS "Version", COALESCE(octet_length(header_json::text),0) AS "HeaderBytes",
              CASE WHEN COALESCE(octet_length(header_json::text),0)<={TavernChatJsonl.MaximumBytes}
                   THEN header_json::text ELSE NULL END AS "HeaderJson"
            FROM tavern_conversations WHERE owner_subject={owner} AND id={id} AND NOT deleted
            """).ToArrayAsync(token);
        var row = rows.SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        if (row.Version != version) throw ChatChanged();
        if (row.HeaderBytes > TavernChatJsonl.MaximumBytes) throw new ArgumentException("TAVERN_AUTHOR_NOTE_LIMIT");
        return row;
    }

    private void Audit(TerminalActor actor, string action, string targetType, string target, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = action, TargetType = targetType, TargetId = target,
            TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
        });

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_AUTHOR_NOTE_CHANGED", inner);
    private static InvalidOperationException ChatChanged() => new("TAVERN_CHAT_VERSION_CHANGED");
    private sealed record AuthorNoteChatState(Guid Id, long Version, int HeaderBytes, string? HeaderJson);
}
