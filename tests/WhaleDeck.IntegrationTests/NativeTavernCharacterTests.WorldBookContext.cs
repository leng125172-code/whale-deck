using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task WorldBookContextBoundsDistinctBodiesBeforeDeserializationAndCombinesHistoryBudget()
    {
        var token = CancellationToken.None;
        var observer = new WorldBookBodyObserver();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(observer).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var actor = Actor("worldbook-context-budget-" + Guid.NewGuid().ToString("N"));
        var now = DateTimeOffset.UtcNow;
        var character = Guid.NewGuid(); var chat = Guid.NewGuid();
        await new TavernCharacterRepository(db).CreateAsync(actor, character, new("Bounded role", "", "", "", "", [], ""), now, "save", token);
        var conversations = new TavernConversationRepository(db);
        await conversations.CreateAsync(actor, chat, character, "Bounded chat", now, static _ => Task.CompletedTask, token);
        var books = new TavernWorldBookRepository(db);
        var bindings = new TavernWorldBookBindingRepository(db);
        static Task Authorize(CancellationToken _) => Task.CompletedTask;
        var entries = Enumerable.Range(0, 63).Select(uid => new TavernWorldEntry(uid, [], [], "", new string('x', 16000))).ToArray();
        var ids = Enumerable.Range(0, 17).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            var draft = new TavernWorldBookDraft("Bounded book", "", entries);
            // Each book is individually valid and exportable; only the combined snapshot is over budget.
            TavernWorldBooks.Validate(draft);
            Assert.True(TavernWorldBookJson.Write(draft).Length <= TavernWorldBooks.MaximumBytes);
            await books.SaveAsync(actor, id, new(0, draft), "save", now, Authorize, token);
        }
        await bindings.SaveAsync(actor, "global", Guid.Empty, new(0, 0, ids[..16]), now, Authorize, token);
        await bindings.SaveAsync(actor, "character", character, new(0, 1, [ids[0]], ids[0]), now, Authorize, token);
        await bindings.SaveAsync(actor, "chat", chat, new(0, 1, [ids[0]]), now, Authorize, token);
        observer.BodyReads = 0;
        var belowLimit = (await conversations.ReadContextAsync(actor.Subject, chat, 1, token))!;
        Assert.Equal(16, belowLimit.WorldBooks!.Books.Length); // Repeated bindings load a body once.
        Assert.Equal(1, observer.BodyReads);
        await bindings.SaveAsync(actor, "global", Guid.Empty, new(1, 0, ids), now, Authorize, token);
        observer.BodyReads = 0;
        var overLimit = await Assert.ThrowsAsync<ArgumentException>(() => conversations.ReadContextAsync(actor.Subject, chat, 1, token));
        Assert.Equal("TAVERN_CONTEXT_LIMIT", overLimit.Message);
        Assert.Equal(0, observer.BodyReads); // Rejected by database byte sizes before loading DraftJson.
        await bindings.SaveAsync(actor, "global", Guid.Empty, new(2, 0, [ids[0]]), now, Authorize, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_messages
                (owner_subject, conversation_id, id, position, speaker, text, excluded, deleted, created_at_utc, updated_at_utc)
            SELECT {actor.Subject}, {chat}, gen_random_uuid(), position, 'user', {new string('y', 16000)}, false, false, now(), now()
            FROM generate_series(1, 1000) AS position
            """);
        var combined = await Assert.ThrowsAsync<ArgumentException>(() => conversations.ReadContextAsync(actor.Subject, chat, 1, token));
        Assert.Equal("TAVERN_CONTEXT_LIMIT", combined.Message);
        // History alone is below 16 MiB; removing bindings makes the same transcript readable.
        await bindings.SaveAsync(actor, "global", Guid.Empty, new(3, 0, []), now, Authorize, token);
        await bindings.SaveAsync(actor, "character", character, new(1, 1, []), now, Authorize, token);
        await bindings.SaveAsync(actor, "chat", chat, new(1, 1, []), now, Authorize, token);
        var historyOnly = (await conversations.ReadContextAsync(actor.Subject, chat, 1, token))!;
        Assert.Equal(1000, historyOnly.Messages.Length); Assert.Empty(historyOnly.WorldBooks!.Books);
    }

    private static async Task VerifyWorldBookContext(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied,
        PlatformDbContext db, Guid character, Guid chat, Guid persona, long personaVersion, Guid first, Guid second)
    {
        const string booksPath = "/api/v1/tavern/worldbooks";
        var contextPath = $"/api/v1/ai/conversations/{chat:D}/context?expectedVersion=1&personaId={persona:D}&personaSettingsVersion={personaVersion}";
        var unbound = (await owner.GetFromJsonAsync<TavernWorldBookPage>(booksPath + "?take=100"))!.Items.First(book => book.Id != first && book.Id != second);
        using (var response = await anonymous.GetAsync(contextPath)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(contextPath)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await other.GetAsync(contextPath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.GetAsync(contextPath.Replace($"personaSettingsVersion={personaVersion}", "personaSettingsVersion=0", StringComparison.Ordinal))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var initial = await Inspect();
        Assert.False(initial.WorldBooksApplied);
        Assert.Equal(2, initial.WorldBooks!.Length);
        Assert.Equal(["global", "character", "persona", "chat"], initial.WorldBookScopes!.Select(scope => scope.Scope));
        var describedFirst = Assert.Single(initial.WorldBooks, book => book.Id == first);
        Assert.Equal(["global", "character", "persona", "chat"], describedFirst.Scopes);
        Assert.True(describedFirst.CharacterPrimary);
        Assert.Equal(["global", "character"], Assert.Single(initial.WorldBooks, book => book.Id == second).Scopes);
        Assert.Equal(persona, Assert.Single(initial.WorldBookScopes!, scope => scope.Scope == "persona").TargetId);
        Assert.DoesNotContain(initial.WorldBooks, book => book.Id == unbound.Id);
        var changed = await Edit(second, "BOUND_BODY_PRIVATE_MARKER");
        var afterBookEdit = await Inspect();
        Assert.NotEqual(initial.SnapshotHash, afterBookEdit.SnapshotHash);
        Assert.Equal(initial.Items, afterBookEdit.Items);
        Assert.Equal(initial.TextTokens, afterBookEdit.TextTokens);
        Assert.Equal(changed.Version, Assert.Single(afterBookEdit.WorldBooks!, book => book.Id == second).Version);
        Assert.DoesNotContain("BOUND_BODY_PRIVATE_MARKER", JsonSerializer.Serialize(afterBookEdit), StringComparison.Ordinal);
        await Edit(unbound.Id, "UNBOUND_BODY_PRIVATE_MARKER");
        Assert.Equal(afterBookEdit.SnapshotHash, (await Inspect()).SnapshotHash);
        var original = await ReadBinding("global", Guid.Empty);
        var reordered = await Bind(original, [.. original.BookIds.Reverse()], null);
        var afterOrder = await Inspect();
        Assert.NotEqual(afterBookEdit.SnapshotHash, afterOrder.SnapshotHash);
        Assert.Equal(reordered.BookIds, Assert.Single(afterOrder.WorldBookScopes!, scope => scope.Scope == "global").BookIds);
        var role = await ReadBinding("character", character);
        var noPrimary = await Bind(role, role.BookIds, null);
        var afterPrimary = await Inspect();
        Assert.NotEqual(afterOrder.SnapshotHash, afterPrimary.SnapshotHash);
        Assert.False(Assert.Single(afterPrimary.WorldBooks!, book => book.Id == first).CharacterPrimary);
        await Bind(noPrimary, role.BookIds, first);

        // Pause after the transaction has read its role/persona snapshot, then change
        // BOTH a binding and a book through product HTTP on independent connections.
        var gate = new WorldBookReadGate();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(db.Database.GetConnectionString()!).AddInterceptors(gate).Options;
        await using (var reader = new PlatformDbContext(options))
        {
            var reading = new TavernConversationRepository(reader).ReadContextAsync("tavern-http-owner", chat, 1,
                CancellationToken.None, new(persona, personaVersion));
            try
            {
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var concurrent = await Bind(reordered, [second], null);
                var laterBook = await Edit(second, "CONCURRENT_NEW_BODY");
                gate.Continue.TrySetResult();
                var snapshot = (await reading)!;
                Assert.Equal(reordered.Version, Assert.Single(snapshot.WorldBooks!.Scopes, scope => scope.Scope == "global").Version);
                Assert.Equal(reordered.BookIds, Assert.Single(snapshot.WorldBooks.Scopes, scope => scope.Scope == "global").BookIds);
                var oldBook = Assert.Single(snapshot.WorldBooks.Books, book => book.Id == second);
                Assert.Equal(changed.Version, oldBook.Version); Assert.Equal("BOUND_BODY_PRIVATE_MARKER", oldBook.Draft.Description);
                var current = await Inspect();
                Assert.Equal(concurrent.Version, Assert.Single(current.WorldBookScopes!, scope => scope.Scope == "global").Version);
                Assert.Equal(laterBook.Version, Assert.Single(current.WorldBooks!, book => book.Id == second).Version);
                await Bind(concurrent, original.BookIds, null);
            }
            finally { gate.Continue.TrySetResult(); await reading; }
        }
        // Missing or removed Persona choices cannot silently substitute another book scope.
        using (var response = await owner.GetAsync(contextPath.Replace($"personaSettingsVersion={personaVersion}", $"personaSettingsVersion={personaVersion + 1}", StringComparison.Ordinal)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        async Task<TavernContextInspection> Inspect()
        {
            using var response = await owner.GetAsync(contextPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            return (await response.Content.ReadFromJsonAsync<TavernContextInspection>())!;
        }
        async Task<TavernWorldBook> Edit(Guid id, string description)
        {
            var saved = (await owner.GetFromJsonAsync<TavernWorldBook>($"{booksPath}/{id:D}"))!;
            using var response = await owner.PutAsJsonAsync($"{booksPath}/{id:D}", new SaveTavernWorldBook(saved.Version, saved.Draft with { Description = description }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernWorldBook>())!;
        }
        async Task<TavernWorldBookBinding> ReadBinding(string scope, Guid target) =>
            (await owner.GetFromJsonAsync<TavernWorldBookBinding>($"{booksPath}/bindings/{scope}/{target:D}"))!;
        async Task<TavernWorldBookBinding> Bind(TavernWorldBookBinding previous, Guid[] selected, Guid? primary)
        {
            using var response = await owner.PutAsJsonAsync($"{booksPath}/bindings/{previous.Scope}/{previous.TargetId:D}",
                new SaveTavernWorldBookBinding(previous.Version, previous.TargetVersion, selected, primary));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernWorldBookBinding>())!;
        }
    }

    private sealed class WorldBookReadGate : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int entered;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("octet_length(draft_json", StringComparison.Ordinal) && Interlocked.Exchange(ref entered, 1) == 0)
            {
                Entered.TrySetResult();
                await Continue.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class WorldBookBodyObserver : DbCommandInterceptor
    {
        public int BodyReads { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("tavern_worldbooks", StringComparison.Ordinal) &&
                command.CommandText.Contains("draft_json", StringComparison.Ordinal) &&
                !command.CommandText.Contains("octet_length", StringComparison.Ordinal)) BodyReads++;
            return ValueTask.FromResult(result);
        }
    }
}
