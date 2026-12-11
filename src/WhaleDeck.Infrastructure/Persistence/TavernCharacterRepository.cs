using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository(PlatformDbContext db) : ITavernCharacterRepository
{
    public async Task<TavernCharacterPage> ListAsync(string owner, TavernCharacterFilter filter, CancellationToken token)
    {
        var tokenSort = filter.Sort is TavernCharacterSort.MostTokens or TavernCharacterSort.LeastTokens;
        if (tokenSort) await BackfillTokenCountsAsync(owner, token);
        var rows = Visible(owner).AsNoTracking();
        rows = ApplyFolder(rows, owner, await ReadLayoutAsync(owner, token), filter);
        if (filter.Search.Length > 0)
        {
            var pattern = "%" + LikeLiteral(filter.Search) + "%";
            rows = rows.Where(row => EF.Functions.ILike(row.Name, pattern, "\\") ||
                row.LibraryTags.Any(tag => EF.Functions.ILike(tag, pattern, "\\")));
        }
        if (filter.FavoritesOnly) rows = rows.Where(row => row.Favorite);
        foreach (var tag in filter.IncludeTags)
        {
            var pattern = LikeLiteral(tag);
            rows = rows.Where(row => row.LibraryTags.Any(value => EF.Functions.ILike(value, pattern, "\\")));
        }
        foreach (var tag in filter.ExcludeTags)
        {
            var pattern = LikeLiteral(tag);
            rows = rows.Where(row => !row.LibraryTags.Any(value => EF.Functions.ILike(value, pattern, "\\")));
        }
        if (filter.Sort is TavernCharacterSort.RecentChats or TavernCharacterSort.MostChats or TavernCharacterSort.LeastChats)
            return await SortByChatsAsync(rows, owner, filter, token);
        var ordered = filter.Sort switch
        {
            TavernCharacterSort.NameDescending => rows.OrderByDescending(row => row.Name),
            TavernCharacterSort.Newest => rows.OrderByDescending(row => row.CreatedAtUtc),
            TavernCharacterSort.Oldest => rows.OrderBy(row => row.CreatedAtUtc),
            TavernCharacterSort.RecentlyEdited => rows.OrderByDescending(row => row.UpdatedAtUtc),
            TavernCharacterSort.Favorites => rows.OrderByDescending(row => row.Favorite).ThenBy(row => row.Name),
            TavernCharacterSort.MostTokens => rows.OrderByDescending(TokenOrder(filter.Tokenizer)).ThenBy(row => row.Name),
            TavernCharacterSort.LeastTokens => rows.OrderBy(TokenOrder(filter.Tokenizer)).ThenBy(row => row.Name),
            _ => rows.OrderBy(row => row.Name)
        };
        var page = await Summaries(ordered.ThenBy(row => row.Id).Skip(filter.Offset).Take(filter.Take + 1),
                tokenSort ? filter.Tokenizer : null)
            .ToArrayAsync(token);
        return page.Length > filter.Take ? new(page[..filter.Take], filter.Offset + filter.Take) : new(page, null);
    }

    public async Task<string[]> ListTagsAsync(string owner, string search, CancellationToken token)
    {
        var pattern = "%" + LikeLiteral(search) + "%";
        var matching = await db.Database.SqlQuery<string>($"""
            SELECT min(tags.tag) AS "Value"
            FROM tavern_characters AS characters
            CROSS JOIN LATERAL unnest(characters.library_tags) AS tags(tag)
            WHERE characters.owner_subject = {owner} AND NOT characters.deleted
              AND tags.tag ILIKE {pattern} ESCAPE '\'
            GROUP BY lower(tags.tag)
            ORDER BY "Value"
            LIMIT 100
            """).ToArrayAsync(token);
        var layout = await ReadLayoutAsync(owner, token);
        var registered = await db.TavernWorldTagReferences.AsNoTracking()
            .Where(row => row.OwnerSubject == owner && row.Active && EF.Functions.ILike(row.Name, pattern, "\\"))
            .Select(row => row.Name).Distinct().OrderBy(name => name).Take(100).ToArrayAsync(token);
        return layout.Tags.Where(tag => tag.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(tag => tag.Name).Union(registered, StringComparer.OrdinalIgnoreCase)
            .Union(matching, StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
    }

    public async Task<TavernCharacter?> FindAsync(string owner, Guid id, CancellationToken token) =>
        (await Visible(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token))?.View();

    public async Task<byte[]?> FindAvatarAsync(string owner, Guid id, CancellationToken token)
    {
        var avatar = await Visible(owner).AsNoTracking().Where(row => row.Id == id)
            .Select(row => new { Bytes = row.CardImage == null ? null : row.CardImage.Bytes }).SingleOrDefaultAsync(token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        return avatar.Bytes;
    }

    public Task<TavernStoredCard?> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernStoredCard?>(async _ =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
            IQueryable<TavernCharacterRecord> query = Visible(owner).AsNoTracking().Include(row => row.CardAssets);
            if (includeImage) query = query.Include(row => row.CardImage);
            var row = await query.SingleOrDefaultAsync(row => row.Id == id, token);
            if (row is null) return null;
            var binding = await db.TavernWorldBookBindings.AsNoTracking().SingleOrDefaultAsync(item =>
                item.OwnerSubject == owner && item.Scope == "character" && item.TargetId == id, token);
            TavernWorldBook? book = null;
            if (binding?.PrimaryBookId is { } primary)
                book = (await db.TavernWorldBooks.AsNoTracking().SingleOrDefaultAsync(item =>
                    item.OwnerSubject == owner && item.Id == primary && !item.Deleted, token))?.View()
                    ?? throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
            var regex = await db.TavernRegexSettings.AsNoTracking().SingleOrDefaultAsync(item =>
                item.OwnerSubject == owner && item.TargetId == id, token);
            var source = regex is null ? row.SourceCardJson : TavernCharacterCard.WithRegex(row.View().Draft, row.SourceCardJson, regex.View().Scripts);
            await transaction.CommitAsync(token);
            return new(row.View(), source, row.CardImage?.Bytes, row.CardAssets?.Archive, book, binding is not null,
                new(id, row.Version, binding?.Version ?? 0));
        }, token);

    public Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token, TavernCardContent? card = null,
        TavernCharacterOrganization? organization = null, TavernCharacterCopySource? copySource = null,
        Func<CancellationToken, Task>? authorize = null)
    {
        if (copySource is not null)
            return CreateCopyAsync(actor, id, draft, now, card, organization, copySource,
                authorize ?? throw new InvalidOperationException("TAVERN_COPY_AUTHORIZATION_REQUIRED"), token);
        return CardWriteAsync(actor, () => CreateCoreAsync(actor, id, draft, now, action, card, organization, token), authorize, token);
    }

    private async Task<TavernCharacter> CreateCoreAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, TavernCardContent? card, TavernCharacterOrganization? organization, CancellationToken token)
    {
        var row = new TavernCharacterRecord
        {
            OwnerSubject = actor.Subject,
            Id = id,
            CreatedAtUtc = now,
            Favorite = organization?.Favorite ?? false,
            LibraryTags = organization?.Tags.ToArray() ?? []
        };
        row.SetDraft(draft, now);
        SetTokenCounts(row, draft);
        if (card is not null) SetCard(row, card);
        else row.SourceCardJson = TavernCharacterCard.UpdateMetadata(null, draft.Metadata);
        db.TavernCharacters.Add(row);
        if (card is not null) await TavernRegexSettingsRepository.ImportCardAsync(db, actor, row, now, token);
        Audit(actor, id, action, now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_characters" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_ID_ALREADY_USED", error);
        }
        return row.View();
    }

    public async Task<TavernCharacter> UpdateOrganizationAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterOrganization organization, DateTimeOffset now, CancellationToken token)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: false, includeAssets: false, token);
        if (row.Favorite == organization.Favorite && row.LibraryTags.SequenceEqual(organization.Tags)) return row.View();
        row.Favorite = organization.Favorite;
        row.LibraryTags = organization.Tags.ToArray();
        row.Version = checked(row.Version + 1);
        Audit(actor, id, "tavern.character.organize", now);
        await db.SaveChangesAsync(token);
        return row.View();
    }

    public async Task<TavernCharacterSummary[]> OrganizeAsync(TerminalActor actor, TavernCharacterReference[] characters,
        TavernCharacterBatchChange change, DateTimeOffset now, CancellationToken token)
    {
        var versions = characters.ToDictionary(reference => reference.Id, reference => reference.ExpectedVersion);
        var ids = versions.Keys.ToArray();
        var rows = await Summaries(Visible(actor.Subject).AsNoTracking().Where(row => ids.Contains(row.Id)))
            .ToArrayAsync(token);
        if (rows.Length != characters.Length)
            throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        if (rows.Any(row => row.Version != versions[row.Id]))
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");

        var updates = await BuildBatchOrganizationsAsync(actor.Subject, rows, change, token);
        if (updates.Any(update => update.Tags.Length > TavernCharacters.MaximumTags))
            throw new ArgumentException("TAVERN_CHARACTER_TAGS_INVALID");

        var saved = rows.Select((row, index) =>
            WriteOrganization(actor, row, updates[index], "tavern.character.organize-batch", now)).ToArray();
        await db.SaveChangesAsync(token);
        return saved;
    }

    public Task<TavernLibraryTagResult> ChangeTagAsync(TerminalActor actor, string tag, string? replacement,
        TavernCharacterReference? openCharacter, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernLibraryTagResult>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var pattern = LikeLiteral(tag);
            var candidates = Visible(actor.Subject).AsNoTracking()
                .Where(row => row.LibraryTags.Any(value => EF.Functions.ILike(value, pattern, "\\")));
            var rows = await Summaries(candidates).ToArrayAsync(token);
            var layoutRecord = await db.TavernLibraryLayouts.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject, token);
            var layout = Layout(layoutRecord);
            var updatedLayout = ChangeLayoutTag(layout, tag, replacement);
            updatedLayout = SetLayout(actor, layoutRecord, layout, updatedLayout, "tavern.library.change-tag", now);
            var comparer = StringComparer.OrdinalIgnoreCase;
            var affected = 0;
            TavernCharacterSummary? updatedCharacter = null;
            foreach (var row in rows)
            {
                var tags = replacement is null
                    ? row.Organization.Tags.Where(value => !comparer.Equals(value, tag)).ToArray()
                    : row.Organization.Tags.Select(value => comparer.Equals(value, tag) ? replacement : value)
                        .Distinct(comparer).ToArray();
                if (tags.SequenceEqual(row.Organization.Tags)) continue;
                var saved = WriteOrganization(actor, row, row.Organization with { Tags = tags },
                    replacement is null ? "tavern.character.remove-library-tag" : "tavern.character.rename-library-tag", now);
                affected++;
                if (openCharacter?.Id == row.Id && openCharacter.ExpectedVersion == row.Version)
                    updatedCharacter = saved;
            }
            var references = await db.TavernWorldTagReferences.Where(row => row.OwnerSubject == actor.Subject && row.Active)
                .Take(TavernWorldFilters.MaximumRegistryRows + 1).ToArrayAsync(token);
            if (references.Length > TavernWorldFilters.MaximumRegistryRows) throw new ArgumentException("TAVERN_WORLD_FILTER_LIMIT");
            var changedReferences = 0;
            foreach (var reference in references.Where(row => comparer.Equals(row.Name, tag)))
            {
                reference.Active = replacement is not null;
                reference.Name = replacement ?? "";
                reference.NameKey = replacement?.ToUpperInvariant() ?? "";
                reference.Version = checked(reference.Version + 1);
                reference.UpdatedAtUtc = now;
                changedReferences++;
            }
            if (changedReferences > 0)
                db.AuditEvents.Add(new()
                {
                    ActorSubject = actor.Subject,
                    Action = "tavern.library.tag-reference-change",
                    TargetType = "tavern-library",
                    TargetId = "tag-references",
                    TraceId = actor.TraceId,
                    SourceIp = actor.SourceIp,
                    OccurredAtUtc = now
                });
            await SaveLibraryChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return new(affected, updatedCharacter, updatedLayout);
        }, token);

    public async Task<TavernCharacter> UpdateAvatarAsync(TerminalActor actor, Guid id, long expectedVersion,
        byte[]? image, DateTimeOffset now, CancellationToken token)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: true, includeAssets: false, token);
        if (image is null && row.CardImage is null) return row.View();
        row.SourceCardJson = TavernCharacterCard.PreserveFormerAvatar(row.SourceCardJson);
        SetImage(row, image);
        row.UpdatedAtUtc = now;
        row.Version = checked(row.Version + 1);
        Audit(actor, id, image is null ? "tavern.character.remove-avatar" : "tavern.character.set-avatar", now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_character_images" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED", error);
        }
        return row.View();
    }

    public Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterDraft draft, DateTimeOffset now, CancellationToken token, TavernCardContent? card = null,
        TavernCharacterOrganization? organization = null, Func<CancellationToken, Task>? authorize = null) =>
        CardWriteAsync(actor, () => UpdateCoreAsync(actor, id, expectedVersion, draft, now, card, organization, token), authorize, token);

    private async Task<TavernCharacter> UpdateCoreAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterDraft draft, DateTimeOffset now, TavernCardContent? card,
        TavernCharacterOrganization? organization, CancellationToken token)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: card?.ReplaceImage == true,
            includeAssets: card is not null, token);
        if (card is not null) SetCard(row, card);
        else row.SourceCardJson = TavernCharacterCard.UpdateMetadata(row.SourceCardJson, draft.Metadata);
        if (organization is not null)
        {
            row.Favorite = organization.Favorite;
            row.LibraryTags = organization.Tags.ToArray();
        }
        row.SetDraft(draft, now);
        SetTokenCounts(row, draft);
        row.Version = checked(row.Version + 1);
        if (card is not null) await TavernRegexSettingsRepository.ImportCardAsync(db, actor, row, now, token);
        Audit(actor, id, card is null ? "tavern.character.edit" : "tavern.character.replace-card", now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_character_images" or "PK_tavern_character_assets" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED", error);
        }
        return row.View();
    }

    public Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: true, includeAssets: true, token);
            row.SetDraft(TavernCharacterRecord.Empty, now);
            row.Cl100kTokens = 0;
            row.O200kTokens = 0;
            row.SourceCardJson = null;
            row.Favorite = false;
            row.LibraryTags = [];
            if (row.CardImage is not null) db.Remove(row.CardImage);
            if (row.CardAssets is not null) db.Remove(row.CardAssets);
            row.Version = checked(row.Version + 1);
            row.Deleted = true;
            Audit(actor, id, "tavern.character.delete", now);
            await db.SaveChangesAsync(token);
            await TavernWorldBookBindingRepository.ClearTargetAsync(db, actor.Subject, "character", id, token);
            await TavernRegexSettingsRepository.ClearCharacterAsync(db, actor.Subject, id, token);
            await TavernAuthorNoteRepository.ClearCharacterAsync(db, actor.Subject, id, token);
            await transaction.CommitAsync(token);
        }, token);

    private IQueryable<TavernCharacterRecord> Visible(string owner) =>
        db.TavernCharacters.Where(row => row.OwnerSubject == owner && !row.Deleted);

    private static IQueryable<TavernCharacterSummary> Summaries(IQueryable<TavernCharacterRecord> rows, TavernTokenizer? tokenizer = null) =>
        rows.Select(row => new TavernCharacterSummary(row.Id, row.Name, row.Version, row.UpdatedAtUtc,
            new TavernCharacterOrganization(row.Favorite, row.LibraryTags),
            tokenizer == null ? null : tokenizer == TavernTokenizer.Cl100kBase ? row.Cl100kTokens : row.O200kTokens));

    private TavernCharacterSummary WriteOrganization(TerminalActor actor, TavernCharacterSummary original,
        TavernCharacterOrganization organization, string action, DateTimeOffset now)
    {
        if (original.Organization.Favorite == organization.Favorite && original.Organization.Tags.SequenceEqual(organization.Tags))
            return original;
        // Attach only the organization columns so bulk changes do not load card bodies or archives.
        var record = new TavernCharacterRecord
        {
            OwnerSubject = actor.Subject,
            Id = original.Id,
            Version = original.Version,
            Favorite = original.Organization.Favorite,
            LibraryTags = original.Organization.Tags
        };
        db.TavernCharacters.Attach(record);
        record.Favorite = organization.Favorite;
        record.LibraryTags = organization.Tags;
        record.Version = checked(record.Version + 1);
        Audit(actor, record.Id, action, now);
        return original with { Version = record.Version, Organization = organization };
    }

    private static string LikeLiteral(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private async Task<TavernCharacterRecord> CurrentAsync(string owner, Guid id, long expectedVersion, bool includeImage,
        bool includeAssets, CancellationToken token)
    {
        var query = Visible(owner);
        if (includeImage) query = query.Include(row => row.CardImage);
        if (includeAssets) query = query.Include(row => row.CardAssets);
        var row = await query.SingleOrDefaultAsync(row => row.Id == id, token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        if (row.Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        return row;
    }

    private void SetCard(TavernCharacterRecord row, TavernCardContent card)
    {
        row.SourceCardJson = card.SourceJson;
        if (card.ReplaceImage) SetImage(row, card.Image);

        if (card.AssetArchive is null)
        {
            if (row.CardAssets is not null) db.Remove(row.CardAssets);
        }
        else if (row.CardAssets is { } assets) assets.Archive = card.AssetArchive;
        else row.CardAssets = new() { OwnerSubject = row.OwnerSubject, CharacterId = row.Id, Archive = card.AssetArchive };
    }

    private void SetImage(TavernCharacterRecord row, byte[]? bytes)
    {
        if (bytes is null)
        {
            if (row.CardImage is not null) db.Remove(row.CardImage);
        }
        else if (row.CardImage is { } image) image.Bytes = bytes;
        else row.CardImage = new() { OwnerSubject = row.OwnerSubject, CharacterId = row.Id, Bytes = bytes };
    }

    private void Audit(TerminalActor actor, Guid id, string action, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject,
            Action = action,
            TargetType = "tavern-character",
            TargetId = id.ToString("D"),
            TraceId = actor.TraceId,
            SourceIp = actor.SourceIp,
            OccurredAtUtc = now
        });
}
