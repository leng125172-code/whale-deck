using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernTemplateRepository(PlatformDbContext db) : ITavernTemplateRepository
{
    public Task<TavernTemplateSettings> ReadAsync(string owner, CancellationToken token) => ReadAsync(db, owner, token);
    internal static async Task<TavernTemplateSettings> ReadAsync(PlatformDbContext db, string owner, CancellationToken token)
    {
        var rows = await db.Database.SqlQuery<SettingsRow>($"""
            SELECT version AS "Version", octet_length(settings_json::text) AS "Bytes",
              CASE WHEN octet_length(settings_json::text)<={TavernTemplateSettingsService.MaximumStoredBytes}
                   THEN settings_json::text ELSE NULL END AS "Json"
            FROM tavern_template_settings WHERE owner_subject={owner}
            """).ToArrayAsync(token);
        var row = rows.SingleOrDefault();
        if (row is null) return TavernTemplateSettingsService.Empty;
        if (row.Bytes > TavernTemplateSettingsService.MaximumStoredBytes || row.Json is null) throw new ArgumentException("TAVERN_TEMPLATE_LIMIT");
        var draft = JsonSerializer.Deserialize<TavernTemplateDraft>(row.Json) ?? throw new ArgumentException("TAVERN_TEMPLATE_INVALID");
        TavernTemplateSettingsService.Validate(draft, token);
        return new(row.Version, draft);
    }
    public Task<TavernTemplateSettings> SaveAsync(TerminalActor actor, SaveTavernTemplateSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernTemplateSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.TavernTemplateSettings.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject, token);
            if ((row?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            if (command.Draft is null || command.ExpectedVersion is < 0 or long.MaxValue) throw new ArgumentException("TAVERN_TEMPLATE_INVALID");
            TavernTemplateSettingsService.Validate(command.Draft, token);
            var json = JsonSerializer.Serialize(command.Draft);
            if (row is null)
            {
                row = new() { OwnerSubject = actor.Subject, SettingsJson = json };
                db.TavernTemplateSettings.Add(row);
            }
            row.SettingsJson = json; row.Version = checked(command.ExpectedVersion + 1);
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject, Action = "tavern.template.save", TargetType = "tavern-template", TargetId = "settings",
                TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
            });
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException error) { throw Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_template_settings" }) { throw Changed(error); }
            await authorize(token);
            await transaction.CommitAsync(token);
            return new(row.Version, JsonSerializer.Deserialize<TavernTemplateDraft>(row.SettingsJson)!);
        }, token);
    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_TEMPLATE_CHANGED", inner);
    private sealed record SettingsRow(long Version, int Bytes, string? Json);
}
