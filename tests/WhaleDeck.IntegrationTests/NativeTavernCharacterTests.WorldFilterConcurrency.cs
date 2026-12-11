using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task WorldFilterBudgetSerializesConcurrentFirstMappingsAndBoundsSnapshotReferences()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var actor = Actor("world-filter-budget-" + Guid.NewGuid().ToString("N")); var now = DateTimeOffset.UtcNow;
        var role = Guid.NewGuid(); var chat = Guid.NewGuid();
        await new TavernCharacterRepository(db).CreateAsync(actor, role, new("Budget role", "", "", "", "", [], ""), now, "save", token,
            organization: new(false, ["one", "two"]));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_world_tag_references(owner_subject,id,name,name_key,active,version,created_at_utc,updated_at_utc)
            SELECT {actor.Subject},gen_random_uuid(),'','',false,1,now(),now() FROM generate_series(1,8191)
            """, token);
        var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        var draft = new TavernWorldBookDraft("budget", "", [new(0, [], [], "", "")]);
        static Task Authorize(CancellationToken _) => Task.CompletedTask;
        async Task<string> Map(Guid id, string name)
        {
            await using var writer = new PlatformDbContext(options);
            try
            {
                await new TavernWorldBookRepository(writer).SaveAsync(actor, id, new(0, draft, [new(0, false, [], [name])]), "save", now, Authorize, token);
                return "saved";
            }
            catch (ArgumentException error) { return error.Message; }
        }
        var outcomes = await Task.WhenAll(Map(firstId, "one"), Map(secondId, "two"));
        Assert.Single(outcomes, result => result == "saved"); Assert.Single(outcomes, result => result == "TAVERN_WORLD_FILTER_LIMIT");
        Assert.Equal(8192, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_world_tag_references WHERE owner_subject={actor.Subject}").SingleAsync(token));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_worldbooks WHERE owner_subject={actor.Subject}").SingleAsync(token));
        Assert.Equal(1, await db.AuditEvents.CountAsync(row => row.ActorSubject == actor.Subject && row.Action == "tavern.worldbook.save", token));
        // Imported references remain untouched; snapshot limits reject the whole read rather than truncating unknown references.
        var entries = Enumerable.Range(0, 129).Select(uid => new TavernWorldEntry(uid, [], [], "refs", "", Source:
            TavernWorldFilters.Write(null, new(uid, false, Enumerable.Range(0, 64).Select(_ => Guid.NewGuid()).ToArray(), []), []))).ToArray();
        var bookId = Guid.NewGuid(); var repository = new TavernWorldBookRepository(db);
        var saved = await repository.SaveAsync(actor, bookId, new(0, draft with { Entries = entries[..128] }), "save", now, Authorize, token);
        var conversations = new TavernConversationRepository(db);
        await conversations.CreateAsync(actor, chat, role, "refs", now, static _ => Task.CompletedTask, token);
        await new TavernWorldBookBindingRepository(db).SaveAsync(actor, "chat", chat, new(0, 1, [bookId]), now, Authorize, token);
        var source = (await conversations.ReadContextAsync(actor.Subject, chat, 1, token))!;
        Assert.Equal(128, Assert.Single(source.WorldBooks!.Books).Draft.Entries!.Length); Assert.Empty(source.WorldFilters!.KnownCharacterIds);
        await repository.SaveAsync(actor, bookId, new(saved.Version, saved.Draft with { Entries = entries }), "save", now, Authorize, token);
        var limit = await Assert.ThrowsAsync<ArgumentException>(() => conversations.ReadContextAsync(actor.Subject, chat, 1, token));
        Assert.Equal("TAVERN_CONTEXT_LIMIT", limit.Message);
    }

    [NativeTavernPostgresFact]
    public async Task GlobalTagDeletionAndMappingShareTheOwnerLockAndCannotReviveDeletedIdentity()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var actor = Actor("world-filter-lock-" + Guid.NewGuid().ToString("N")); var now = DateTimeOffset.UtcNow;
        var role = Guid.NewGuid(); var book = Guid.NewGuid();
        await new TavernCharacterRepository(db).CreateAsync(actor, role, new("Lock role", "", "", "", "", [], ""), now, "save", token,
            organization: new(false, ["race"]));
        var draft = new TavernWorldBookDraft("race", "", [new(0, [], [], "", "")]);
        static Task Authorize(CancellationToken _) => Task.CompletedTask;
        var saved = await new TavernWorldBookRepository(db).SaveAsync(actor, book, new(0, draft, [new(0, false, [], ["race"])]), "save", now, Authorize, token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Hold(CancellationToken current) { entered.TrySetResult(); await release.Task.WaitAsync(current); }
        await using var deletingDb = new PlatformDbContext(options);
        var deletion = new TavernCharacterRepository(deletingDb).ChangeTagAsync(actor, "race", null, null, now, Hold, token);
        var gate = new WorldFilterBudgetReadGate();
        var waitingOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options;
        await using var savingDb = new PlatformDbContext(waitingOptions);
        Task<TavernWorldBook>? saving = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            saving = new TavernWorldBookRepository(savingDb).SaveAsync(actor with { TraceId = "world-filter-after-delete" }, book,
                new(saved.Version, saved.Draft, [new(0, false, [], ["race"])]), "save", now, Authorize, token);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(TimeSpan.FromMilliseconds(150), token);
            Assert.False(saving.IsCompleted);
            release.TrySetResult(); await deletion;
            var failure = await Assert.ThrowsAsync<ArgumentException>(() => saving);
            Assert.Equal("TAVERN_WORLD_FILTER_REFERENCE_INVALID", failure.Message);
        }
        finally
        {
            release.TrySetResult(); await deletion;
            if (saving is not null) { try { await saving; } catch (ArgumentException) { } }
        }
        Assert.Equal(saved.Version, (await new TavernWorldBookRepository(db).ReadAsync(actor.Subject, book, token))!.Version);
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(row => row.ActorSubject == actor.Subject && row.TraceId == "world-filter-after-delete", token));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_world_tag_references WHERE owner_subject={actor.Subject} AND active").SingleAsync(token));
    }

    private sealed class WorldFilterBudgetReadGate : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO tavern_worldbook_budgets", StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("tavern_worldbook_budgets", StringComparison.Ordinal) && command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
                Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
}
