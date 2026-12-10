using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernRegexSettingsRepository(PlatformDbContext db) : ITavernRegexSettingsRepository
{
    public async Task<TavernRegexSettings> ReadAsync(string owner, Guid target, CancellationToken token)
    {
        await RequireCharacter(owner, target, false, token);
        return (await db.TavernRegexSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.TargetId == target, token))?.View()
            ?? TavernRegexSettingsService.Empty(target);
    }

    public Task<TavernRegexSettings> SaveAsync(TerminalActor actor, Guid target, SaveTavernRegexSettings command,
        string action, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Transaction(actor, [target], async () =>
        {
            var row = await Current(actor.Subject, target, command.ExpectedVersion, token);
            row.Enabled = command.Enabled; row.ScriptsJson = JsonSerializer.Serialize(command.Scripts);
            row.Version = checked(command.ExpectedVersion + 1); Audit(actor, target, action, now);
            return row;
        }, row => row.View(), authorize, token);

    public Task<TavernRegexMoveResult> MoveAsync(TerminalActor actor, Guid source, MoveTavernRegexScript command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Transaction(actor, [source, command.TargetId], async () =>
        {
            var from = await Current(actor.Subject, source, command.ExpectedVersion, token);
            var to = await Current(actor.Subject, command.TargetId, command.TargetExpectedVersion, token);
            var original = from.View(); var destination = to.View();
            var script = original.Scripts.SingleOrDefault(item => item.Id == command.ScriptId)
                ?? throw new KeyNotFoundException("TAVERN_REGEX_SCRIPT_NOT_FOUND");
            if (destination.Scripts.Any(item => item.Id == script.Id)) throw TavernRegexSettingsService.Changed();
            var additions = destination.Scripts.Append(script).ToArray();
            TavernRegexSettingsService.Validate(new(command.TargetExpectedVersion, destination.Enabled, additions));
            from.ScriptsJson = JsonSerializer.Serialize(original.Scripts.Where(item => item.Id != command.ScriptId));
            to.ScriptsJson = JsonSerializer.Serialize(additions);
            from.Version = checked(command.ExpectedVersion + 1); to.Version = checked(command.TargetExpectedVersion + 1);
            // Moving a rule never grants execution to the destination scope.
            Audit(actor, source, "move-from", now); Audit(actor, command.TargetId, "move-to", now);
            return (From: from, To: to);
        }, rows => new TavernRegexMoveResult(rows.From.View(), rows.To.View()), authorize, token);

    private Task<TResult> Transaction<TRow, TResult>(TerminalActor actor, Guid[] targets, Func<Task<TRow>> update,
        Func<TRow, TResult> view, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TResult>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '3s'", token);
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({actor.Subject}, 57377))", token);
                foreach (var target in targets.Distinct().Order()) await RequireCharacter(actor.Subject, target, true, token);
                var row = await update();
                await db.SaveChangesAsync(token);
                var bytes = await db.Database.SqlQuery<long>($"""SELECT coalesce(sum(octet_length(scripts_json::text)), 0)::bigint AS "Value" FROM tavern_regex_settings WHERE owner_subject = {actor.Subject}""").SingleAsync(token);
                var scopes = await db.TavernRegexSettings.CountAsync(item => item.OwnerSubject == actor.Subject && item.ScriptsJson != "[]", token);
                if (bytes > 16 * 1024 * 1024 || scopes > 256) throw new InvalidOperationException("TAVERN_REGEX_BUDGET");
                await authorize(token); await transaction.CommitAsync(token); return view(row);
            }
            catch (DbUpdateConcurrencyException error) { throw TavernRegexSettingsService.Changed(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            { throw TavernRegexSettingsService.Changed(error); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
            { throw new InvalidOperationException("TAVERN_REGEX_BUSY", error); }
        }, token);

    private async Task<TavernRegexSettingsRecord> Current(string owner, Guid target, long version, CancellationToken token)
    {
        var row = await db.TavernRegexSettings.SingleOrDefaultAsync(item => item.OwnerSubject == owner && item.TargetId == target, token);
        if ((row?.Version ?? 0) != version) throw TavernRegexSettingsService.Changed();
        if (row is null)
        {
            row = new() { OwnerSubject = owner, TargetId = target, CharacterId = target == Guid.Empty ? null : target, Enabled = target == Guid.Empty };
            db.TavernRegexSettings.Add(row);
        }
        return row;
    }

    private async Task RequireCharacter(string owner, Guid target, bool locked, CancellationToken token)
    {
        if (target == Guid.Empty) return;
        var found = locked
            ? (await db.Database.SqlQuery<Guid>($"""SELECT id AS "Value" FROM tavern_characters WHERE owner_subject = {owner} AND id = {target} AND NOT deleted FOR SHARE""").ToArrayAsync(token)).Length > 0
            : await db.TavernCharacters.AnyAsync(row => row.OwnerSubject == owner && row.Id == target && !row.Deleted, token);
        if (!found) throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
    }

    private void Audit(TerminalActor actor, Guid target, string action, DateTimeOffset now) => db.AuditEvents.Add(new()
    {
        ActorSubject = actor.Subject,
        Action = "tavern.regex." + action,
        TargetType = "tavern-regex-settings",
        TargetId = target.ToString("D"),
        TraceId = actor.TraceId,
        SourceIp = actor.SourceIp,
        OccurredAtUtc = now
    });

    internal static Task ClearCharacterAsync(PlatformDbContext db, string owner, Guid target, CancellationToken token) =>
        db.TavernRegexSettings.Where(row => row.OwnerSubject == owner && row.TargetId == target)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Enabled, false).SetProperty(row => row.ScriptsJson, "[]")
                .SetProperty(row => row.Version, row => row.Version + 1), token);
}
