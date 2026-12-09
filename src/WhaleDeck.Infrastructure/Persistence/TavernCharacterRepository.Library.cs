using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    public async Task<TavernLibraryLayout> ReadLayoutAsync(string owner, CancellationToken token) =>
        Layout(await db.TavernLibraryLayouts.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token));

    public async Task<TavernLibraryLayout> SaveLayoutAsync(TerminalActor actor, TavernLibraryLayout layout, DateTimeOffset now,
        CancellationToken token)
    {
        var (record, current) = await CurrentLayoutAsync(actor.Subject, layout.Version, token);
        var saved = SetLayout(actor, record, current, layout, "tavern.library.save-layout", now);
        await SaveLibraryChangesAsync(token);
        return saved;
    }

    public Task<TavernLibraryBackup> ReadLibraryBackupAsync(string owner, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernLibraryBackup>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var layout = await ReadLayoutAsync(owner, token);
            var characters = await Visible(owner).AsNoTracking().OrderBy(row => row.Id)
                .Take(TavernCharacters.MaximumLibraryBackupCharacters + 1)
                .Select(row => new TavernLibraryAssignment(row.Id, row.Favorite, row.LibraryTags)).ToArrayAsync(token);
            if (characters.Length > TavernCharacters.MaximumLibraryBackupCharacters)
                throw new ArgumentException("TAVERN_LIBRARY_BACKUP_LIMIT");
            await transaction.CommitAsync(token);
            return new(1, layout.FoldersEnabled, layout.Tags, characters);
        }, token);

    public async Task<TavernLibraryRestoreResult> RestoreLibraryAsync(TerminalActor actor, RestoreTavernLibrary command,
        DateTimeOffset now, CancellationToken token)
    {
        var (record, current) = await CurrentLayoutAsync(actor.Subject, command.ExpectedVersion, token);
        var assignments = command.Backup.Characters.ToDictionary(row => row.Id);
        var ids = assignments.Keys.ToArray();
        var characters = await Summaries(Visible(actor.Subject).AsNoTracking().Where(row => ids.Contains(row.Id)))
            .ToArrayAsync(token);
        var updated = 0;
        TavernCharacterSummary? open = null;
        foreach (var row in characters)
        {
            var assignment = assignments[row.Id];
            var saved = WriteOrganization(actor, row, new(assignment.Favorite, assignment.Tags), "tavern.character.restore-library", now);
            if (saved.Version == row.Version) continue;
            updated++;
            if (command.OpenCharacter?.Id == row.Id && command.OpenCharacter.ExpectedVersion == row.Version)
                open = saved;
        }
        var requested = new TavernLibraryLayout(current.Version, command.Backup.FoldersEnabled, command.Backup.Tags);
        var layout = SetLayout(actor, record, current, requested, "tavern.library.restore", now, forceWrite: true);
        await SaveLibraryChangesAsync(token);
        return new(updated, assignments.Count - characters.Length, layout, open);
    }

    private IQueryable<TavernCharacterRecord> ApplyFolder(IQueryable<TavernCharacterRecord> rows, string owner,
        TavernLibraryLayout layout, TavernCharacterFilter filter)
    {
        if (filter.Folder is { } requested)
        {
            if (!layout.FoldersEnabled || !layout.Tags.Any(tag =>
                tag.Folder is "open" or "closed" && string.Equals(tag.Name, requested, StringComparison.OrdinalIgnoreCase)))
                throw new KeyNotFoundException("TAVERN_LIBRARY_FOLDER_NOT_FOUND");
            var pattern = LikeLiteral(requested);
            return rows.Where(row => row.LibraryTags.Any(value => EF.Functions.ILike(value, pattern, "\\")));
        }
        if (!layout.FoldersEnabled) return rows;
        var hidden = layout.Tags.Where(tag => tag.Folder == "closed" &&
                !filter.IncludeTags.Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            .Select(tag => LikeLiteral(tag.Name)).ToArray();
        if (hidden.Length == 0) return rows;
        var hiddenIds = db.Database.SqlQuery<Guid>($"""
            SELECT card.id AS "Value"
            FROM tavern_characters AS card
            WHERE card.owner_subject = {owner} AND NOT card.deleted
              AND EXISTS (
                SELECT 1 FROM unnest(card.library_tags) AS assigned(tag)
                CROSS JOIN unnest({hidden}::text[]) AS excluded(pattern)
                WHERE assigned.tag ILIKE excluded.pattern ESCAPE '\'
              )
            """);
        return rows.Where(row => !hiddenIds.Contains(row.Id));
    }

    private async Task<(TavernLibraryLayoutRecord? Record, TavernLibraryLayout Layout)> CurrentLayoutAsync(string owner,
        long expected, CancellationToken token)
    {
        var record = await db.TavernLibraryLayouts.SingleOrDefaultAsync(row => row.OwnerSubject == owner, token);
        var current = Layout(record);
        if (current.Version != expected) throw new InvalidOperationException("TAVERN_LIBRARY_LAYOUT_CHANGED");
        return (record, current);
    }

    private static TavernLibraryLayout Layout(TavernLibraryLayoutRecord? record) =>
        record is null ? new(0, false, []) : new(record.Version, record.FoldersEnabled,
            JsonSerializer.Deserialize<TavernLibraryTagStyle[]>(record.TagsJson) ?? []);

    private TavernLibraryLayout SetLayout(TerminalActor actor, TavernLibraryLayoutRecord? record, TavernLibraryLayout current,
        TavernLibraryLayout requested, string action, DateTimeOffset now, bool forceWrite = false)
    {
        if (!forceWrite && current.FoldersEnabled == requested.FoldersEnabled && current.Tags.SequenceEqual(requested.Tags))
            return current;
        var saved = requested with { Version = checked(current.Version + 1) };
        if (record is null)
        {
            record = new() { OwnerSubject = actor.Subject };
            db.TavernLibraryLayouts.Add(record);
        }
        record.Version = saved.Version;
        record.FoldersEnabled = saved.FoldersEnabled;
        record.TagsJson = JsonSerializer.Serialize(saved.Tags);
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject,
            Action = action,
            TargetType = "tavern-library",
            TargetId = "layout",
            TraceId = actor.TraceId,
            SourceIp = actor.SourceIp,
            OccurredAtUtc = now
        });
        return saved;
    }

    private static TavernLibraryLayout ChangeLayoutTag(TavernLibraryLayout layout, string name, string? replacement)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var hasTarget = replacement is not null && !comparer.Equals(name, replacement) &&
            layout.Tags.Any(style => comparer.Equals(style.Name, replacement));
        var tags = new List<TavernLibraryTagStyle>();
        foreach (var tag in layout.Tags)
        {
            if (!comparer.Equals(tag.Name, name)) tags.Add(tag);
            else if (replacement is not null && !hasTarget) tags.Add(tag with { Name = replacement });
        }
        return layout with { Tags = [.. tags] };
    }

    private async Task SaveLibraryChangesAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error) when (error.Entries.Any(entry => entry.Entity is TavernLibraryLayoutRecord))
        {
            throw new InvalidOperationException("TAVERN_LIBRARY_LAYOUT_CHANGED", error);
        }
        catch (DbUpdateConcurrencyException error) when (error.Entries.Any(entry => entry.Entity is TavernWorldTagReferenceRecord or TavernCharacterRecord))
        {
            throw new InvalidOperationException("TAVERN_WORLD_FILTER_CHANGED", error);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_library_layouts" })
        {
            throw new InvalidOperationException("TAVERN_LIBRARY_LAYOUT_CHANGED", error);
        }
    }
}
