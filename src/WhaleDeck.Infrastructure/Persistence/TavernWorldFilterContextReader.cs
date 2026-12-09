using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

internal static class TavernWorldFilterContextReader
{
    // The caller owns the existing RepeatableRead transaction, including the selected role's tags.
    internal static async Task<TavernWorldFilterContext> ReadAsync(PlatformDbContext db, string owner,
        TavernWorldBookContextSource books, string[] roleTags, CancellationToken token)
    {
        var characters = new HashSet<Guid>();
        var tags = new HashSet<Guid>();
        foreach (var entry in books.Books.SelectMany(book => book.Draft.Entries!))
        {
            token.ThrowIfCancellationRequested();
            if (!TavernWorldFilters.TryRead(entry.Source, out var filter) || filter is null) continue;
            characters.UnionWith(filter.CharacterIds); tags.UnionWith(filter.TagIds);
            if (characters.Count + tags.Count > TavernWorldFilters.MaximumSnapshotReferences)
                throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        }
        if (characters.Count + tags.Count == 0) return TavernWorldFilterContext.Empty;
        var characterIds = characters.ToArray(); var tagIds = tags.ToArray();
        var owned = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == owner && characterIds.Contains(row.Id))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.Version, row.Deleted }).ToArrayAsync(token);
        var registered = await db.TavernWorldTagReferences.AsNoTracking().Where(row => row.OwnerSubject == owner && tagIds.Contains(row.Id))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.Name, row.Version, row.Active }).ToArrayAsync(token);
        var membership = roleTags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Characters = owned, Tags = registered }));
        return new(owned.Select(row => row.Id).ToArray(), registered.Select(row => row.Id).ToArray(),
            registered.Where(row => row.Active && membership.Contains(row.Name)).Select(row => row.Id).ToArray(), Convert.ToHexString(digest));
    }
}
