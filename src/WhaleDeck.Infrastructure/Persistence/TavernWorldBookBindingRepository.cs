using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernWorldBookBindingRepository(PlatformDbContext db) : ITavernWorldBookBindingRepository
{
    public Task<TavernWorldBookBinding> ReadAsync(string owner, string scope, Guid target, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldBookBinding>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var version = await TargetVersion(owner, scope, target, false, token);
            var record = await db.TavernWorldBookBindings.AsNoTracking().SingleOrDefaultAsync(row =>
                row.OwnerSubject == owner && row.Scope == scope && row.TargetId == target, token);
            var result = await View(owner, scope, target, version, record, token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<TavernWorldBookBinding> SaveAsync(TerminalActor actor, string scope, Guid target,
        SaveTavernWorldBookBinding command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldBookBinding>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var targetVersion = await TargetVersion(actor.Subject, scope, target, true, token);
            if (targetVersion != command.TargetVersion) throw Changed();
            var record = await db.TavernWorldBookBindings.SingleOrDefaultAsync(row =>
                row.OwnerSubject == actor.Subject && row.Scope == scope && row.TargetId == target, token);
            if ((record?.Version ?? 0) != command.ExpectedVersion) throw Changed();
            var ids = command.BookIds!;
            if (await db.TavernWorldBooks.CountAsync(row => row.OwnerSubject == actor.Subject && !row.Deleted && ids.Contains(row.Id), token) != ids.Length)
                throw new KeyNotFoundException("TAVERN_WORLDBOOK_NOT_FOUND");
            if (record is null)
            {
                record = new() { OwnerSubject = actor.Subject, Scope = scope, TargetId = target };
                db.TavernWorldBookBindings.Add(record);
            }
            record.BookIds = JsonSerializer.Serialize(ids);
            record.PrimaryBookId = command.PrimaryBookId;
            record.Version = checked(command.ExpectedVersion + 1);
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject,
                Action = "tavern.worldbook.bind",
                TargetType = "tavern-worldbook-binding",
                TargetId = scope + ":" + target.ToString("D"),
                TraceId = actor.TraceId,
                SourceIp = actor.SourceIp,
                OccurredAtUtc = now
            });
            await db.SaveChangesAsync(token);
            var result = await View(actor.Subject, scope, target, targetVersion, record, token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    private async Task<long> TargetVersion(string owner, string scope, Guid target, bool locking, CancellationToken token)
    {
        if (scope == "global") return 0;
        if (scope == "persona")
        {
            var row = locking
                ? (await db.TavernPersonaSettings.FromSqlInterpolated($"SELECT * FROM tavern_persona_settings WHERE owner_subject = {owner} FOR UPDATE").AsNoTracking().ToArrayAsync(token)).SingleOrDefault()
                : await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(item => item.OwnerSubject == owner, token);
            if (row?.View().Draft.Personas?.Any(item => item.Id == target) != true) throw Missing();
            return row.Version;
        }
        if (scope == "character")
        {
            var row = locking
                ? (await db.TavernCharacters.FromSqlInterpolated($"SELECT * FROM tavern_characters WHERE owner_subject = {owner} AND id = {target} AND NOT deleted FOR UPDATE").AsNoTracking().ToArrayAsync(token)).SingleOrDefault()
                : await db.TavernCharacters.AsNoTracking().SingleOrDefaultAsync(item => item.OwnerSubject == owner && item.Id == target && !item.Deleted, token);
            return row?.Version ?? throw Missing();
        }
        if (scope == "chat")
        {
            var row = locking
                ? (await db.TavernConversations.FromSqlInterpolated($"SELECT * FROM tavern_conversations WHERE owner_subject = {owner} AND id = {target} AND NOT deleted FOR UPDATE").AsNoTracking().ToArrayAsync(token)).SingleOrDefault()
                : await db.TavernConversations.AsNoTracking().SingleOrDefaultAsync(item => item.OwnerSubject == owner && item.Id == target && !item.Deleted, token);
            return row?.Version ?? throw Missing();
        }
        throw new ArgumentException("TAVERN_WORLDBOOK_BINDING_INVALID");
    }

    private async Task<TavernWorldBookBinding> View(string owner, string scope, Guid target, long targetVersion,
        TavernWorldBookBindingRecord? record, CancellationToken token)
    {
        var available = await db.TavernWorldBooks.AsNoTracking().Where(row => row.OwnerSubject == owner && !row.Deleted)
            .OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new TavernWorldBookSummary(row.Id, row.Version, row.Name, row.EntryCount, row.UpdatedAtUtc)).ToArrayAsync(token);
        return new(scope, target, record?.Version ?? 0, targetVersion, record?.Ids() ?? [], available, record?.PrimaryBookId);
    }

    internal static Task ClearTargetAsync(PlatformDbContext db, string owner, string scope, Guid target, CancellationToken token) =>
        db.TavernWorldBookBindings.Where(row => row.OwnerSubject == owner && row.Scope == scope && row.TargetId == target && row.BookIds != "[]")
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.BookIds, "[]").SetProperty(row => row.PrimaryBookId, (Guid?)null).SetProperty(row => row.Version, row => row.Version + 1), token);

    private static KeyNotFoundException Missing() => new("TAVERN_WORLDBOOK_TARGET_NOT_FOUND");
    private static InvalidOperationException Changed() => new("TAVERN_WORLDBOOK_BINDING_CHANGED");
}
