using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernPromptRepository(PlatformDbContext db) : ITavernPromptRepository
{
    public async Task<TavernPromptSettings> ReadAsync(string owner, CancellationToken token) =>
        (await db.TavernPromptSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernPrompts.Empty;

    public async Task<TavernPromptSettings> SaveAsync(TerminalActor actor, SaveTavernPrompts command,
        DateTimeOffset now, CancellationToken token)
    {
        var record = await db.TavernPromptSettings.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject, token);
        if ((record?.Version ?? 0) != command.ExpectedVersion) throw Changed();
        var json = JsonSerializer.Serialize(command.Draft);
        if (record is null)
        {
            record = new() { OwnerSubject = actor.Subject, SettingsJson = json };
            db.TavernPromptSettings.Add(record);
        }
        record.SettingsJson = json;
        record.Version = checked(command.ExpectedVersion + 1);
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject,
            Action = "tavern.prompt.save",
            TargetType = "tavern-prompt",
            TargetId = "settings",
            TraceId = actor.TraceId,
            SourceIp = actor.SourceIp,
            OccurredAtUtc = now
        });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error) { throw Changed(error); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_prompt_settings" })
        { throw Changed(error); }
        return record.View();
    }

    private static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_PROMPT_CHANGED", inner);
}
