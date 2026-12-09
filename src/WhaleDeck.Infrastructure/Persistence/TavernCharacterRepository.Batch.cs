using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    private async Task<TavernCharacterOrganization[]> BuildBatchOrganizationsAsync(string owner,
        TavernCharacterSummary[] rows, TavernCharacterBatchChange change, CancellationToken token)
    {
        if (change.Operation == TavernLibraryTagOperation.ClearAll)
            return rows.Select(row => new TavernCharacterOrganization(change.Favorite ?? row.Organization.Favorite, [])).ToArray();

        var comparer = StringComparer.OrdinalIgnoreCase;
        if (change.Operation == TavernLibraryTagOperation.ClearShared)
        {
            var shared = rows[0].Organization.Tags.ToHashSet(comparer);
            foreach (var row in rows.Skip(1))
                shared.IntersectWith(row.Organization.Tags);
            return rows.Select(row => new TavernCharacterOrganization(change.Favorite ?? row.Organization.Favorite,
                row.Organization.Tags.Except(shared, comparer).ToArray())).ToArray();
        }

        if (change.Operation is TavernLibraryTagOperation.AdoptAll or TavernLibraryTagOperation.AdoptExisting)
        {
            var existing = change.Operation == TavernLibraryTagOperation.AdoptExisting
                ? await ReadExistingTagsAsync(owner, token) : null;
            var embedded = await ReadEmbeddedBatchTagsAsync(owner, rows, existing, token);
            return rows.Select(row => new TavernCharacterOrganization(change.Favorite ?? row.Organization.Favorite,
                row.Organization.Tags.Union(embedded[row.Id], comparer).ToArray())).ToArray();
        }

        return rows.Select(row => new TavernCharacterOrganization(change.Favorite ?? row.Organization.Favorite,
            row.Organization.Tags.Except(change.RemoveTags, comparer).Union(change.AddTags, comparer).ToArray())).ToArray();
    }

    private async Task<Dictionary<Guid, string[]>> ReadEmbeddedBatchTagsAsync(string owner,
        TavernCharacterSummary[] rows, Dictionary<string, string>? existing, CancellationToken token)
    {
        var versions = rows.ToDictionary(row => row.Id, row => row.Version);
        var ids = versions.Keys.ToArray();
        var result = new Dictionary<Guid, string[]>(ids.Length);
        var sources = Visible(owner).AsNoTracking().Where(row => ids.Contains(row.Id))
            .Select(row => new { row.Id, row.Version, row.SourceCardJson }).AsAsyncEnumerable();
        await foreach (var source in sources.WithCancellation(token))
        {
            if (versions[source.Id] != source.Version)
                throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
            // Older imported cards may contain duplicates or labels outside the library's limits.
            var tags = TavernCharacterCard.ReadMetadata(source.SourceCardJson)?.EmbeddedTags ?? [];
            result.Add(source.Id, TavernCharacters.EligibleLibraryTags(tags)
                .Select(tag => existing is null ? tag : existing.GetValueOrDefault(tag)).OfType<string>()
                .Take(TavernCharacters.MaximumTags + 1).ToArray());
        }
        if (result.Count != rows.Length)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        return result;
    }

    public async Task<Dictionary<string, string>> ReadExistingTagsAsync(string owner, CancellationToken token)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var assigned = await db.Database.SqlQuery<string>($"""
            SELECT min(assigned.tag) AS "Value"
            FROM tavern_characters AS card
            CROSS JOIN LATERAL unnest(card.library_tags) AS assigned(tag)
            WHERE card.owner_subject = {owner} AND NOT card.deleted
            GROUP BY lower(assigned.tag)
            """).ToArrayAsync(token);
        var saved = (await ReadLayoutAsync(owner, token)).Tags.Select(tag => tag.Name);
        var registered = await db.TavernWorldTagReferences.AsNoTracking()
            .Where(row => row.OwnerSubject == owner && row.Active).Select(row => row.Name).ToArrayAsync(token);
        return saved.Union(assigned, comparer).Union(registered, comparer).ToDictionary(tag => tag, comparer);
    }
}
