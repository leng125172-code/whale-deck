using Microsoft.EntityFrameworkCore;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository
{
    private sealed record HistoryMacroRow(Guid Id, long Position, string Speaker, string Text, string? Name,
        bool Excluded, bool IsSystem, int? SwipeCount, int? SwipeIndex, bool SwipeNull, bool SwipeUnsupported);

    // Read only bounded scalar swipe metadata, never unselected candidate bodies or archive payloads.
    // Ordering includes excluded rows so public macro indices match the saved chat, not the current page.
    private IQueryable<HistoryMacroRow> HistoryMacroRows(string owner, Guid conversation) =>
        db.Database.SqlQuery<HistoryMacroRow>($$"""
            SELECT id AS "Id", position AS "Position", speaker AS "Speaker", text AS "Text", excluded AS "Excluded",
                CASE WHEN identity_json IS NOT NULL THEN identity_json->>'Name'
                     WHEN speaker = 'user' AND jsonb_typeof(source_json->'name') = 'string'
                          AND length(source_json->>'name') <= 120 THEN source_json->>'name'
                END AS "Name",
                COALESCE(source_json->'is_system' NOT IN ('null'::jsonb, 'false'::jsonb, '0'::jsonb, '""'::jsonb), false) AS "IsSystem",
                CASE WHEN jsonb_typeof(source_json->'swipes') = 'array'
                     THEN jsonb_array_length(source_json->'swipes') END AS "SwipeCount",
                CASE WHEN (source_json->'swipe_id')::text ~ '^-?[0-9]{1,8}$'
                     THEN (source_json->>'swipe_id')::integer END AS "SwipeIndex",
                COALESCE(source_json->'swipe_id' = 'null'::jsonb, false) AS "SwipeNull",
                COALESCE(source_json ? 'swipe_id' AND source_json->'swipe_id' <> 'null'::jsonb
                    AND NOT ((source_json->'swipe_id')::text ~ '^-?[0-9]{1,8}$'), false) AS "SwipeUnsupported"
            FROM tavern_messages
            WHERE owner_subject = {{owner}} AND conversation_id = {{conversation}} AND NOT deleted
            """).OrderBy(row => row.Position).ThenBy(row => row.Id);
}
