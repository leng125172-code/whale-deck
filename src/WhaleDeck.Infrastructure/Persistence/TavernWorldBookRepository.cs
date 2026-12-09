using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernWorldBookRepository(PlatformDbContext db) : ITavernWorldBookRepository
{
    public async Task<TavernWorldBookPage> ListAsync(string owner, string search, int offset, int take, CancellationToken token)
    {
        var rows = Visible(owner).AsNoTracking();
        if (search.Length > 0)
        {
            var pattern = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            rows = rows.Where(row => EF.Functions.ILike(row.Name, pattern, "\\"));
        }
        var page = await rows.OrderBy(row => row.Name).ThenBy(row => row.Id).Skip(offset).Take(take + 1)
            .Select(row => new TavernWorldBookSummary(row.Id, row.Version, row.Name, row.EntryCount, row.UpdatedAtUtc)).ToArrayAsync(token);
        return new(page.Take(take).ToArray(), page.Length > take ? offset + take : null);
    }

    public async Task<TavernWorldBook?> ReadAsync(string owner, Guid id, CancellationToken token) =>
        (await Visible(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token))?.View();

    public Task<TavernWorldBook> SaveAsync(TerminalActor actor, Guid id, SaveTavernWorldBook command, string action,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldBook>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await LockBudgetAsync(db, actor.Subject, token);
            var row = await db.TavernWorldBooks.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject && item.Id == id, token);
            if (row?.Deleted == true) throw new InvalidOperationException("TAVERN_WORLDBOOK_ID_USED");
            if (row is null)
            {
                if (command.ExpectedVersion != 0) throw Missing();
                if (await Visible(actor.Subject).CountAsync(token) >= TavernWorldBooks.MaximumBooks)
                    throw new InvalidOperationException("TAVERN_WORLDBOOK_BUDGET");
                row = new() { OwnerSubject = actor.Subject, Id = id, CreatedAtUtc = now, DraftJson = "{}" };
                db.TavernWorldBooks.Add(row);
            }
            CheckVersion(row, command.ExpectedVersion);
            var draft = await ResolveFiltersAsync(actor.Subject, command.Draft!, command.FilterBindings, now, token);
            TavernWorldBookJson.Write(draft);
            row.Version = checked(command.ExpectedVersion + 1);
            row.Name = draft.Name!;
            row.EntryCount = draft.Entries!.Length;
            row.DraftJson = JsonSerializer.Serialize(draft);
            row.UpdatedAtUtc = now;
            Audit(actor, id, action, now);
            await db.SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return row.View();
        }, token);

    public Task DeleteAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await LockBudgetAsync(db, actor.Subject, token);
            var row = await db.TavernWorldBooks.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject && item.Id == id, token) ?? throw Missing();
            if (row.Deleted)
            {
                if (row.Version - 1 != version) throw Changed();
                await authorize(token);
                await transaction.CommitAsync(token);
                return;
            }
            CheckVersion(row, version);
            row.Version = checked(row.Version + 1);
            row.Deleted = true; row.Name = ""; row.EntryCount = 0; row.DraftJson = "{}"; row.UpdatedAtUtc = now;
            Audit(actor, id, "delete", now);
            await db.SaveChangesAsync(token);
            var bookId = id.ToString("D");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE tavern_worldbook_bindings SET book_ids = book_ids - {bookId}, version = version + 1,
                    primary_book_id = CASE WHEN primary_book_id = {id} THEN NULL ELSE primary_book_id END
                WHERE owner_subject = {actor.Subject} AND book_ids @> jsonb_build_array({bookId})
                """, token);
            await authorize(token);
            await transaction.CommitAsync(token);
        });

    public Task<TavernWorldBook> ExportAsync(TerminalActor actor, Guid id, long version, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernWorldBook>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var row = await Visible(actor.Subject).AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token) ?? throw Missing();
            CheckVersion(row, version);
            var result = row.View();
            // Validate the complete response before adding its export audit.
            TavernWorldBookJson.Write(result.Draft);
            Audit(actor, id, "export", now);
            await db.SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    internal static async Task LockBudgetAsync(PlatformDbContext db, string owner, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tavern_worldbook_budgets (owner_subject) VALUES ({owner}) ON CONFLICT DO NOTHING", token);
        await db.TavernWorldBookBudgets.FromSqlInterpolated($"SELECT * FROM tavern_worldbook_budgets WHERE owner_subject = {owner} FOR UPDATE")
            .AsNoTracking().ToArrayAsync(token);
    }

    private IQueryable<TavernWorldBookRecord> Visible(string owner) => db.TavernWorldBooks.Where(row => row.OwnerSubject == owner && !row.Deleted);
    private static void CheckVersion(TavernWorldBookRecord row, long version)
    {
        if (row.Version != version) throw Changed();
    }
    private static InvalidOperationException Changed() => new("TAVERN_WORLDBOOK_CHANGED");
    private static KeyNotFoundException Missing() => new("TAVERN_WORLDBOOK_NOT_FOUND");
    private void Audit(TerminalActor actor, Guid id, string action, DateTimeOffset now) => db.AuditEvents.Add(new()
    {
        ActorSubject = actor.Subject,
        Action = "tavern.worldbook." + action,
        TargetType = "tavern-worldbook",
        TargetId = id.ToString("D"),
        TraceId = actor.TraceId,
        SourceIp = actor.SourceIp,
        OccurredAtUtc = now
    });
}
