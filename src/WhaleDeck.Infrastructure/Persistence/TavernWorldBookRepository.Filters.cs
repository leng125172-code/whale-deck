using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernWorldBookRepository
{
    public async Task<TavernWorldCharacterReference[]> ResolveCharacterReferencesAsync(string owner, Guid[] ids, CancellationToken token) =>
        await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == owner && ids.Contains(row.Id))
            .OrderBy(row => row.Id).Select(row => new TavernWorldCharacterReference(row.Id, row.Deleted ? null : row.Name, !row.Deleted)).ToArrayAsync(token);

    public async Task<TavernWorldTagReference[]> ResolveTagReferencesAsync(string owner, Guid[] ids, CancellationToken token) =>
        await db.TavernWorldTagReferences.AsNoTracking().Where(row => row.OwnerSubject == owner && ids.Contains(row.Id))
            .OrderBy(row => row.Id).Select(row => new TavernWorldTagReference(row.Id, row.Active ? row.Name : null, row.Active)).ToArrayAsync(token);

    private async Task<TavernWorldBookDraft> ResolveFiltersAsync(string owner, TavernWorldBookDraft draft,
        TavernWorldFilterBinding[]? bindings, DateTimeOffset now, CancellationToken token)
    {
        bindings = TavernWorldFilters.NormalizeBindings(draft, bindings);
        if (bindings is not { Length: > 0 }) return draft;
        var requestedCharacters = bindings.SelectMany(binding => binding.CharacterIds).Distinct().ToArray();
        var requestedTags = bindings.SelectMany(binding => binding.TagNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var retainedIds = bindings.SelectMany(binding => binding.TagIds!).Distinct().ToArray();
        if (requestedCharacters.Length > TavernWorldFilters.MaximumSnapshotReferences || requestedTags.Length + retainedIds.Length > TavernWorldFilters.MaximumRegistryRows)
            throw new ArgumentException("TAVERN_WORLD_FILTER_LIMIT");
        var owned = await db.TavernCharacters.AsNoTracking()
            .Where(row => row.OwnerSubject == owner && !row.Deleted && requestedCharacters.Contains(row.Id)).Select(row => row.Id).ToArrayAsync(token);
        if (owned.Length != requestedCharacters.Length) throw ReferenceInvalid();
        var registry = await db.TavernWorldTagReferences.Where(row => row.OwnerSubject == owner)
            .OrderBy(row => row.Id).Take(TavernWorldFilters.MaximumRegistryRows + 1).ToListAsync(token);
        if (registry.Count > TavernWorldFilters.MaximumRegistryRows) throw new ArgumentException("TAVERN_WORLD_FILTER_LIMIT");
        var ownedTags = registry.Select(row => row.Id).ToHashSet();
        if (retainedIds.Any(id => !ownedTags.Contains(id))) throw ReferenceInvalid();
        var active = registry.Where(row => row.Active).GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var missing = requestedTags.Where(name => !active.ContainsKey(name)).ToArray();
        if (missing.Length > 0)
        {
            // A new mapping selects a current catalog value, not an inferred upstream tag ID.
            var assigned = await db.Database.SqlQuery<string>($"""
                SELECT DISTINCT tags.tag AS "Value" FROM tavern_characters AS card
                CROSS JOIN LATERAL unnest(card.library_tags) AS tags(tag)
                JOIN unnest({missing}::text[]) AS requested(name) ON requested.name = tags.tag
                WHERE card.owner_subject = {owner} AND NOT card.deleted
                """).ToArrayAsync(token);
            var layout = await new TavernCharacterRepository(db).ReadLayoutAsync(owner, token);
            var available = assigned.Concat(layout.Tags.Select(tag => tag.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in missing)
            {
                if (!available.Contains(name)) throw ReferenceInvalid();
                if (registry.Count == TavernWorldFilters.MaximumRegistryRows) throw new ArgumentException("TAVERN_WORLD_FILTER_LIMIT");
                var row = new TavernWorldTagReferenceRecord
                {
                    OwnerSubject = owner,
                    Id = Guid.NewGuid(),
                    Name = name,
                    NameKey = name.ToUpperInvariant(),
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                registry.Add(row); active.Add(name, row); db.TavernWorldTagReferences.Add(row);
            }
        }
        var byUid = bindings.ToDictionary(binding => binding.Uid);
        var entries = draft.Entries!.Select(entry => byUid.TryGetValue(entry.Uid, out var binding)
            ? entry with
            {
                Source = TavernWorldFilters.Write(entry.Source, binding,
                binding.TagIds!.Concat(binding.TagNames.Select(name => active[name].Id)).Distinct().ToArray())
            }
            : entry).ToArray();
        return draft with { Entries = entries };
    }

    private static ArgumentException ReferenceInvalid() => new("TAVERN_WORLD_FILTER_REFERENCE_INVALID");
}
