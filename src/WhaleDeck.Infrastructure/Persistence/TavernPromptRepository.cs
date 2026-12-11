using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernPromptRepository(PlatformDbContext db) : ITavernPromptRepository
{
    public Task<TavernPromptSettings> ReadAsync(string owner, CancellationToken token) => ReadAsync(db, owner, token);
    internal static async Task<TavernPromptSettings> ReadAsync(PlatformDbContext db, string owner, CancellationToken token)
    {
        var rows = await db.Database.SqlQuery<PromptRow>($"""
            SELECT version AS "Version", octet_length(settings_json::text) AS "Bytes",
              CASE WHEN octet_length(settings_json::text)<={TavernPrompts.MaximumStoredBytes}
                   THEN settings_json::text ELSE NULL END AS "Json"
            FROM tavern_prompt_settings WHERE owner_subject={owner}
            """).ToArrayAsync(token);
        var row = rows.SingleOrDefault();
        if (row is null) return TavernPrompts.Empty;
        if (row.Bytes > TavernPrompts.MaximumStoredBytes || row.Json is null) throw new ArgumentException("TAVERN_PROMPT_LIMIT");
        return new(row.Version, Parse(row.Json));
    }

    public Task<TavernPromptSettings> SaveAsync(TerminalActor actor, SaveTavernPrompts command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (command.ExpectedVersion is < 0 or long.MaxValue) throw new ArgumentException("TAVERN_PROMPT_INVALID");
        // Snapshot nested arrays before any asynchronous database read or execution-strategy retry.
        var frozen = command with { Draft = TavernPrompts.Freeze(command.Draft) };
        return db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPromptSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            // A repair write must not transfer the previous, potentially oversized JSON body.
            var previous = await db.TavernPromptSettings.AsNoTracking().Where(row => row.OwnerSubject == actor.Subject)
                .Select(row => (long?)row.Version).SingleOrDefaultAsync(token);
            if ((previous ?? 0) != frozen.ExpectedVersion) throw Changed();
            var json = JsonSerializer.Serialize(frozen.Draft);
            var record = new TavernPromptSettingsRecord
            {
                OwnerSubject = actor.Subject, Version = checked(frozen.ExpectedVersion + 1), SettingsJson = json
            };
            if (previous is null) db.TavernPromptSettings.Add(record);
            else
            {
                var entry = db.Attach(record);
                entry.Property(row => row.Version).OriginalValue = frozen.ExpectedVersion;
                entry.Property(row => row.Version).IsModified = true;
                entry.Property(row => row.SettingsJson).IsModified = true;
            }
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject, Action = "tavern.prompt.save", TargetType = "tavern-prompt", TargetId = "settings",
                TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
            });
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException error) { throw Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_prompt_settings" }) { throw Changed(error); }
            await authorize(token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return new(record.Version, Parse(json));
        }, token);
    }

    private static TavernPromptDraft Parse(string json)
    {
        try
        {
            var draft = JsonSerializer.Deserialize<TavernPromptDraft>(json) ?? throw new ArgumentException("TAVERN_PROMPT_INVALID");
            TavernPrompts.Validate(draft);
            return draft;
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_PROMPT_INVALID"); }
    }
    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_PROMPT_CHANGED", inner);
    private sealed record PromptRow(long Version, int Bytes, string? Json);
}
