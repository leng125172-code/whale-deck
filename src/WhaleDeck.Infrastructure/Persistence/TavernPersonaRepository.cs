using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernPersonaRepository(PlatformDbContext db) : ITavernPersonaRepository
{
    public async Task<TavernPersonaSettings> ReadAsync(string owner, CancellationToken token) =>
        (await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernPersonas.Empty;

    public async Task<TavernPersonaSettings> SaveAsync(TerminalActor actor, SaveTavernPersonas command,
        DateTimeOffset now, CancellationToken token)
    {
        var record = await db.TavernPersonaSettings.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject, token);
        if ((record?.Version ?? 0) != command.ExpectedVersion) throw Changed();
        if (record is null)
        {
            record = new() { OwnerSubject = actor.Subject, SettingsJson = "{}" };
            db.TavernPersonaSettings.Add(record);
        }
        record.SettingsJson = JsonSerializer.Serialize(command.Draft);
        record.Version = checked(command.ExpectedVersion + 1);
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject,
            Action = "tavern.persona.save",
            TargetType = "tavern-persona",
            TargetId = "settings",
            TraceId = actor.TraceId,
            SourceIp = actor.SourceIp,
            OccurredAtUtc = now
        });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error) { throw Changed(error); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_persona_settings" })
        { throw Changed(error); }
        return record.View();
    }

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_PERSONA_CHANGED", inner);
}
