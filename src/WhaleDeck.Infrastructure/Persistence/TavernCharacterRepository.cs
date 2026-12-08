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

    public async Task<byte[]?> FindAvatarAsync(string owner, Guid id, CancellationToken token)
    {
        var avatar = await Visible(owner).AsNoTracking().Where(row => row.Id == id)
            .Select(row => new { Bytes = row.CardImage == null ? null : row.CardImage.Bytes }).SingleOrDefaultAsync(token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        return avatar.Bytes;
    }

    public async Task<TavernStoredCard?> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token)
    {
        IQueryable<TavernCharacterRecord> query = Visible(owner).AsNoTracking().Include(row => row.CardAssets);
        if (includeImage) query = query.Include(row => row.CardImage);
        var row = await query.SingleOrDefaultAsync(row => row.Id == id, token);
        return row is null ? null : new(row.View(), row.SourceCardJson, row.CardImage?.Bytes, row.CardAssets?.Archive);
    }

    public async Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token, TavernCardContent? card = null)
    {
        var row = new TavernCharacterRecord { OwnerSubject = actor.Subject, Id = id };
        row.SetDraft(draft, now);
        if (card is not null) SetCard(row, card);
        else row.SourceCardJson = TavernCharacterCard.UpdateMetadata(null, draft.Metadata);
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

    public async Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterDraft draft, DateTimeOffset now, CancellationToken token, TavernCardContent? card = null)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: card?.ReplaceImage == true,
            includeAssets: card is not null, token);
        if (card is not null) SetCard(row, card);
        else row.SourceCardJson = TavernCharacterCard.UpdateMetadata(row.SourceCardJson, draft.Metadata);
        row.SetDraft(draft, now);
        row.Version = checked(row.Version + 1);
        Audit(actor, id, card is null ? "tavern.character.edit" : "tavern.character.replace-card", now);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_character_images" or "PK_tavern_character_assets" })
        {
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED", error);
        }
        return row.View();
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token)
    {
        var row = await CurrentAsync(actor.Subject, id, expectedVersion, includeImage: true, includeAssets: true, token);
        row.SetDraft(TavernCharacterRecord.Empty, now);
        row.SourceCardJson = null;
        if (row.CardImage is not null) db.Remove(row.CardImage);
        if (row.CardAssets is not null) db.Remove(row.CardAssets);
        row.Version = checked(row.Version + 1);
        row.Deleted = true;
        Audit(actor, id, "tavern.character.delete", now);
        await db.SaveChangesAsync(token);
    }

    private IQueryable<TavernCharacterRecord> Visible(string owner) =>
        db.TavernCharacters.Where(row => row.OwnerSubject == owner && !row.Deleted);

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
            ActorSubject = actor.Subject, Action = action, TargetType = "tavern-character", TargetId = id.ToString("D"),
            TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
        });
}
