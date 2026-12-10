using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernWorldTimedRepository(PlatformDbContext db) : ITavernWorldTimedRepository
{
    public Task<TavernWorldTimedCommit> CommitAsync(TerminalActor actor, Guid conversation, long conversationVersion,
        TavernWorldTimedPreparation prepared, TavernPersonaSelection? persona, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldTimedCommit>(async _ =>
        {
            await authorize(token);
            if (conversation == Guid.Empty || conversationVersion < 1 || prepared.TimedVersion < 0 || prepared.DryRun)
                throw new ArgumentException("TAVERN_WORLD_TIMED_INVALID");
            TavernWorldTimedEffects.Validate(prepared.NextState, token);
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            // Hold the verified transcript stable against appends, removals, edits, swipes and deletion.
            var locked = await db.TavernConversations.FromSqlInterpolated($"""
                SELECT * FROM tavern_conversations
                WHERE owner_subject = {actor.Subject} AND id = {conversation} AND NOT deleted
                FOR SHARE
                """).AsNoTracking().ToArrayAsync(token);
            if (locked.Length == 0) throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
            var source = await new TavernConversationRepository(db).ReadContextCoreAsync(actor.Subject, conversation,
                conversationVersion, persona, token) ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
            if (source.TimedWorld!.Version != prepared.TimedVersion ||
                TavernWorldTimedActivation.Fingerprint(source, token, prepared.MacroTime) != prepared.ContextFingerprint) throw Changed();
            var row = await db.TavernWorldTimedStates.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject &&
                item.ConversationId == conversation, token);
            if ((row?.Version ?? 0) != prepared.TimedVersion) throw Changed();
            if (row is null)
            {
                row = new() { OwnerSubject = actor.Subject, ConversationId = conversation, StateJson = "{}" };
                db.TavernWorldTimedStates.Add(row);
            }
            row.StateJson = JsonSerializer.Serialize(prepared.NextState);
            row.Version = checked(prepared.TimedVersion + 1); row.UpdatedAtUtc = now;
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject,
                Action = "tavern.worldbook.timed-activation",
                TargetType = "tavern-conversation",
                TargetId = conversation.ToString("D"),
                TraceId = actor.TraceId,
                SourceIp = actor.SourceIp,
                OccurredAtUtc = now
            });
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException error) { throw Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_world_timed_states" })
            { throw Changed(error); }
            await authorize(token);
            await transaction.CommitAsync(token);
            return new(row.Version, prepared.Activation, prepared.MacroTime);
        }, token);

    private static InvalidOperationException Changed(Exception? error = null) => new("TAVERN_WORLD_TIMED_CHANGED", error);
}
