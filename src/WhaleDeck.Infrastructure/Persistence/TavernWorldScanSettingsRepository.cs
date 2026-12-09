using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernWorldScanSettingsRepository(PlatformDbContext db) : ITavernWorldScanSettingsRepository
{
    public async Task<TavernWorldScanSettings> ReadAsync(string owner, CancellationToken token) =>
        (await db.TavernWorldScanSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernWorldScanSettingsService.Empty;

    public Task<TavernWorldScanSettings> SaveAsync(TerminalActor actor, SaveTavernWorldScanSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldScanSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.TavernWorldScanSettings.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject, token);
            if ((row?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            if (row is null)
            {
                row = new() { OwnerSubject = actor.Subject, SettingsJson = "{}" };
                db.TavernWorldScanSettings.Add(row);
            }
            row.SettingsJson = JsonSerializer.Serialize(command.Draft);
            row.Version = checked(command.ExpectedVersion + 1);
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject,
                Action = "tavern.worldbook.scan-settings",
                TargetType = "tavern-worldbook-settings",
                TargetId = "settings",
                TraceId = actor.TraceId,
                SourceIp = actor.SourceIp,
                OccurredAtUtc = now
            });
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException error) { throw Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_world_scan_settings" })
            { throw Changed(error); }
            await authorize(token);
            await transaction.CommitAsync(token);
            return row.View();
        }, token);

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_WORLD_SCAN_CHANGED", inner);
}
