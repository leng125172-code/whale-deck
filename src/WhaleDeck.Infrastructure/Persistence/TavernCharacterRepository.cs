using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernCharacterRepository(PlatformDbContext db) : ITavernCharacterRepository
{
    public async Task<TavernCharacterPage> ListAsync(string owner, string search, int offset, int take, CancellationToken token)
    {
        var rows = Visible(owner).AsNoTracking();
        if (search.Length > 0)
        {
            var escaped = search.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
            var pattern = "%" + escaped + "%";
            rows = rows.Where(row => EF.Functions.ILike(row.Name, pattern, "\\"));
        }
        var page = await rows.OrderBy(row => row.Name).ThenBy(row => row.Id).Skip(offset).Take(take + 1)
            .Select(row => new TavernCharacterSummary(row.Id, row.Name, row.Version, row.UpdatedAtUtc))
            .ToArrayAsync(token);
        return page.Length > take ? new(page[..take], offset + take) : new(page, null);
    }

    public async Task<TavernCharacter?> FindAsync(string owner, Guid id, CancellationToken token) =>
        (await Visible(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token))?.View();

    public async Task<TavernStoredCard?> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token)
    {
        var query = Visible(owner).AsNoTracking();
        if (includeImage) query = query.Include(row => row.CardImage);
        var row = await query.SingleOrDefaultAsync(row => row.Id == id, token);
        return row is null ? null : new(row.View(), row.SourceCardJson, row.CardImage?.Bytes);
    }

    public async Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token, string? sourceJson = null, byte[]? image = null)
    {
        var row = new TavernCharacterRecord { OwnerSubject = actor.Subject, Id = id };
        row.SetDraft(draft, now);
        row.SourceCardJson = sourceJson;
        if (image is not null) SetImage(row, image);
        db.TavernCharacters.Add(row);
        Audit(actor, id, action, now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_characters" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_ID_ALREADY_USED", error);
        }
        return row.View();
    }

    public async Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterDraft draft, DateTimeOffset now, CancellationToken token, string? sourceJson = null, byte[]? image = null)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: image is not null, token);
        row.SetDraft(draft, now);
        if (sourceJson is not null) row.SourceCardJson = sourceJson;
        if (image is not null) SetImage(row, image);
        row.Version = checked(row.Version + 1);
        Audit(actor, id, sourceJson is null ? "tavern.character.edit" : "tavern.character.replace-card", now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_character_images" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED", error);
        }
        return row.View();
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: true, token);
        row.SetDraft(TavernCharacterRecord.Empty, now);
        row.SourceCardJson = null;
        if (row.CardImage is not null) db.Remove(row.CardImage);
        row.Version = checked(row.Version + 1);
        row.Deleted = true;
        Audit(actor, id, "tavern.character.delete", now);
        await db.SaveChangesAsync(token);
    }

    private IQueryable<TavernCharacterRecord> Visible(string owner) =>
        db.TavernCharacters.Where(row => row.OwnerSubject == owner && !row.Deleted);

    private async Task<TavernCharacterRecord> CurrentAsync(string owner, Guid id, long expectedVersion, bool includeImage, CancellationToken token)
    {
        var query = Visible(owner);
        if (includeImage) query = query.Include(row => row.CardImage);
        var row = await query.SingleOrDefaultAsync(row => row.Id == id, token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        if (row.Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        return row;
    }

    private static void SetImage(TavernCharacterRecord row, byte[] image)
    {
        if (row.CardImage is { } existing) existing.Bytes = image;
        else row.CardImage = new() { OwnerSubject = row.OwnerSubject, CharacterId = row.Id, Bytes = image };
    }

    private void Audit(TerminalActor actor, Guid id, string action, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = action, TargetType = "tavern-character", TargetId = id.ToString("D"),
            TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
        });
}
