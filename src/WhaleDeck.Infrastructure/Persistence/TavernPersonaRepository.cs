using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernPersonaRepository(PlatformDbContext db) : ITavernPersonaRepository
{
    public Task<TavernPersonaSettings> ReadAsync(string owner, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var record = await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token);
            var result = record is null ? TavernPersonas.Empty : await ViewAsync(record, token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<byte[]?> ReadAvatarAsync(string owner, Guid id, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<byte[]?>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var record = await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token);
            RequirePersona(record, id);
            var image = await db.TavernPersonaAvatars.AsNoTracking()
                .Where(row => row.OwnerSubject == owner && row.PersonaId == id).Select(row => row.Image).SingleOrDefaultAsync(token);
            await transaction.CommitAsync(token);
            return image;
        }, token);

    public Task<TavernPersonaSettings> SaveAsync(TerminalActor actor, SaveTavernPersonas command,
        DateTimeOffset now, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await db.TavernPersonaSettings.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject, token);
            if ((record?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            if (record is null)
            {
                record = new() { OwnerSubject = actor.Subject, SettingsJson = "{}" };
                db.TavernPersonaSettings.Add(record);
            }
            record.SettingsJson = JsonSerializer.Serialize(command.Draft);
            record.Version = checked(command.ExpectedVersion + 1);
            Audit(actor, "save", "settings", now);
            await SaveChangesAsync(token);
            var ids = command.Draft!.Personas!.Select(item => item.Id).ToArray();
            await db.TavernPersonaAvatars.Where(row => row.OwnerSubject == actor.Subject && !ids.Contains(row.PersonaId))
                .ExecuteDeleteAsync(token);
            var result = await ViewAsync(record, token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<TavernPersonaSettings> SaveAvatarAsync(TerminalActor actor, Guid id, long version, byte[]? image,
        DateTimeOffset now, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await db.TavernPersonaSettings.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject, token);
            RequirePersona(record, id);
            if (record!.Version != version) throw Changed();
            var avatar = await db.TavernPersonaAvatars.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.PersonaId == id, token);
            if (image is null)
            {
                if (avatar is not null) db.TavernPersonaAvatars.Remove(avatar);
            }
            else if (avatar is not null) avatar.Image = image;
            else db.TavernPersonaAvatars.Add(new() { OwnerSubject = actor.Subject, PersonaId = id, Image = image });
            record.Version = checked(version + 1);
            Audit(actor, image is null ? "avatar-remove" : "avatar-replace", id.ToString("D"), now);
            await SaveChangesAsync(token);
            var result = await ViewAsync(record, token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    private async Task<TavernPersonaSettings> ViewAsync(TavernPersonaSettingsRecord record, CancellationToken token)
    {
        var result = record.View();
        var ids = result.Draft.Personas!.Select(item => item.Id).ToArray();
        var avatars = await db.TavernPersonaAvatars.AsNoTracking()
            .Where(row => row.OwnerSubject == record.OwnerSubject && ids.Contains(row.PersonaId))
            .OrderBy(row => row.PersonaId).Select(row => row.PersonaId).ToArrayAsync(token);
        return result with { AvatarIds = avatars };
    }

    private static void RequirePersona(TavernPersonaSettingsRecord? record, Guid id)
    {
        if (record is null || !record.View().Draft.Personas!.Any(item => item.Id == id))
            throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
    }

    private async Task SaveChangesAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error) { throw Changed(error); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_persona_settings" or "PK_tavern_persona_avatars" })
        { throw Changed(error); }
    }

    private void Audit(TerminalActor actor, string action, string target, DateTimeOffset now) => db.AuditEvents.Add(new()
    {
        ActorSubject = actor.Subject,
        Action = "tavern.persona." + action,
        TargetType = "tavern-persona",
        TargetId = target,
        TraceId = actor.TraceId,
        SourceIp = actor.SourceIp,
        OccurredAtUtc = now
    });

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_PERSONA_CHANGED", inner);
}
