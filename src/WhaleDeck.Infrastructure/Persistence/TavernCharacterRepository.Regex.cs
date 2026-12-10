using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    private async Task<TavernCharacter> CardWriteAsync(TerminalActor actor, Func<Task<TavernCharacter>> write,
        Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is not null) return await WriteAsync();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<TavernCharacter>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            try
            {
                var result = await WriteAsync();
                await transaction.CommitAsync(token); return result;
            }
            catch (DbUpdateConcurrencyException error)
            { throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED", error); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
            { throw new InvalidOperationException("TAVERN_REGEX_BUSY", error); }
        }, token);

        async Task<TavernCharacter> WriteAsync()
        {
            await TavernRegexSettingsRepository.LockOwnerAsync(db, actor.Subject, token);
            var result = await write();
            await TavernRegexSettingsRepository.CheckBudgetAsync(db, actor.Subject, token);
            if (authorize is not null) await authorize(token);
            return result;
        }
    }
}
