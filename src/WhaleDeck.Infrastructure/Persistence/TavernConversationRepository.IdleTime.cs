using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository
{
    private sealed record IdleTimeRow(DateTimeOffset CreatedAtUtc, string? SendDateJson, bool Oversized);

    // Called after the bounded history scan, inside its repeatable-read transaction.
    // Read only the selected timestamp, never every imported archive or swipe body.
    private async Task<TavernIdleTimeSnapshot> ReadIdleTimeAsync(string owner, Guid conversation, Guid? message,
        int remainingBytes, CancellationToken token)
    {
        if (message is null) return TavernIdleTimeSnapshot.Empty;
        var row = await db.Database.SqlQuery<IdleTimeRow>($$"""
            SELECT created_at_utc AS "CreatedAtUtc",
                CASE WHEN source_json->'send_date' IS NULL OR source_json->'send_date' = 'null'::jsonb THEN NULL
                     WHEN octet_length((source_json->'send_date')::text) <= {{remainingBytes}}
                     THEN (source_json->'send_date')::text END AS "SendDateJson",
                CASE WHEN source_json->'send_date' IS NULL OR source_json->'send_date' = 'null'::jsonb THEN false
                     ELSE octet_length((source_json->'send_date')::text) > {{remainingBytes}} END AS "Oversized"
            FROM tavern_messages
            WHERE owner_subject = {{owner}} AND conversation_id = {{conversation}} AND id = {{message}} AND NOT deleted
            """).SingleAsync(token);
        if (row.Oversized) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        // Match the existing canonical JSONL export: local/missing/JSON-null dates
        // use CreatedAtUtc; other JSON types and legacy strings remain untouched.
        var date = row.SendDateJson ?? JsonSerializer.Serialize(row.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        if (Encoding.UTF8.GetByteCount(date) > remainingBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        return new(message, date);
    }
}
