using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

internal static class TavernWorldBookContextReader
{
    private sealed record BookSize(Guid Id, long Version, long Bytes);

    // Called inside the transcript repository's existing RepeatableRead transaction.
    internal static async Task<(TavernWorldBookContextSource Source, int Bytes)> ReadAsync(PlatformDbContext db, string owner,
        Guid character, Guid chat, Guid? persona, int remainingBytes, CancellationToken token)
    {
        var records = await db.TavernWorldBookBindings.AsNoTracking().Where(row => row.OwnerSubject == owner &&
            ((row.Scope == "global" && row.TargetId == Guid.Empty) || (row.Scope == "character" && row.TargetId == character) ||
             (row.Scope == "persona" && persona.HasValue && row.TargetId == persona.Value) || (row.Scope == "chat" && row.TargetId == chat)))
            .ToArrayAsync(token);
        var scopes = TavernWorldBookContext.EmptyScopes(character, chat, persona).Select(empty =>
        {
            var row = records.SingleOrDefault(item => item.Scope == empty.Scope);
            return row is null ? empty : new TavernWorldBookContextScope(row.Scope, row.TargetId, row.Version, row.Ids(), row.PrimaryBookId);
        }).ToArray();
        var ids = scopes.SelectMany(scope => scope.BookIds).Distinct().ToArray();
        if (ids.Length > TavernWorldBooks.MaximumBooks) throw Limit();
        var settings = (await db.TavernWorldScanSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernWorldScanSettingsService.Empty;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(scopes).Length + JsonSerializer.SerializeToUtf8Bytes(settings).Length;
        if (ids.Length == 0) return (new(scopes, [], settings), bytes <= remainingBytes ? bytes : throw Limit());
        // Check stored sizes before loading or deserializing any world-book body.
        var sizes = await db.Database.SqlQuery<BookSize>($"""
            SELECT id AS "Id", version AS "Version", octet_length(draft_json::text)::bigint AS "Bytes"
            FROM tavern_worldbooks WHERE owner_subject = {owner} AND id = ANY({ids}) AND NOT deleted
            LIMIT 65
            """).ToArrayAsync(token);
        if (sizes.Length != ids.Length) throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
        var total = sizes.Sum(row => row.Bytes) + bytes;
        if (total > remainingBytes) throw Limit();
        var rows = await db.TavernWorldBooks.AsNoTracking().Where(row => row.OwnerSubject == owner && ids.Contains(row.Id) && !row.Deleted)
            .OrderBy(row => row.Id).ToArrayAsync(token);
        var books = rows.Select(row => row.View()).ToArray();
        foreach (var book in books) TavernWorldBooks.Validate(book.Draft);
        return (new(scopes, books, settings), checked((int)total));
    }

    private static ArgumentException Limit() => new("TAVERN_CONTEXT_LIMIT");
}
