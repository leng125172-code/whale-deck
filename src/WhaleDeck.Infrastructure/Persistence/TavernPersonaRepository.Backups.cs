using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernPersonaRepository
{
    public Task<TavernPersonaSettings> ExportAsync(TerminalActor actor, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var rows = await db.TavernPersonaSettings.FromSqlInterpolated($"""
                SELECT * FROM tavern_persona_settings WHERE owner_subject = {actor.Subject} FOR SHARE
                """).AsNoTracking().ToArrayAsync(token);
            var result = rows.SingleOrDefault()?.View() ?? TavernPersonas.Empty;
            Audit(actor, "backup", "settings", now);
            await SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);
}
