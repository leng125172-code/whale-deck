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
    private static async Task VerifyWorldKeywordScan(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied,
        PlatformDbContext db, WorldKeywordReadGate keywordGate)
    {
        const string path = "/api/v1/tavern/worldbook-scan-settings";
        const string booksPath = "/api/v1/tavern/worldbooks";
        foreach (var (client, code) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
            using (var response = await client.GetAsync(path)) Assert.Equal(code, response.StatusCode);
        var original = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(path))!;
        Assert.Equal(TavernWorldScanSettingsService.Empty, original);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(0, new(1001)))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        async Task<TavernWorldScanSettings> Save(long version, TavernWorldScanDraft draft)
        {
            using var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(version, draft));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernWorldScanSettings>())!;
        }
        var settings = await Save(0, new(1));
        Assert.Equal(1, settings.Version);
        Assert.Equal(0, (await other.GetFromJsonAsync<TavernWorldScanSettings>(path))!.Version);
        using (var response = await owner.GetAsync(path)) Assert.True(response.Headers.CacheControl!.NoStore);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(0, new()))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new SaveTavernWorldScanSettings(1, new())) })
        {
            request.Headers.Add("Origin", "http://outside.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await denied.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(0, new()))) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("scan-role", "extra-description", "", "", "", [], "", new(CreatorNotes: "author-notes")))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(role, "scan-chat")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var personas = (await owner.GetFromJsonAsync<TavernPersonaSettings>("/api/v1/tavern/personas"))!;
        using (var response = await owner.PostAsJsonAsync($"/api/v1/ai/conversations/{chat:D}/messages",
            new AppendTavernMessage(Guid.NewGuid(), 1, "message", new(null, personas.Version)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = Enumerable.Range(0, 36).Select(uid => new TavernWorldEntry(uid, ["message"], [], "entry-" + uid, "WORLD_SCAN_BODY_MUST_NOT_LEAK")).ToArray();
        entries[1] = entries[1] with { Keys = ["我"] };
        entries[2] = entries[2] with { Keys = ["extra-description"], Source = JsonSerializer.SerializeToElement(new { matchCharacterDescription = true }) };
        entries[3] = entries[3] with { Keys = ["author-notes"], Source = JsonSerializer.SerializeToElement(new { matchCreatorNotes = true }) };
        var draft = new TavernWorldBookDraft("scan-book", "", entries);
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/{book:D}", new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 2, [book]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scanPath = $"/api/v1/ai/conversations/{chat:D}/worldbook-scan?expectedVersion=2&personaSettingsVersion={personas.Version}";
        foreach (var (client, code) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden), (other, HttpStatusCode.NotFound) })
            using (var response = await client.GetAsync(scanPath)) Assert.Equal(code, response.StatusCode);
        TavernWorldKeywordScanResult first;
        using (var response = await owner.GetAsync(scanPath))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("WORLD_SCAN_BODY_MUST_NOT_LEAK", text, StringComparison.Ordinal);
            first = (await response.Content.ReadFromJsonAsync<TavernWorldKeywordScanResult>())!;
        }
        Assert.Equal(1, first.SettingsVersion); Assert.Equal(30, first.Items.Length); Assert.Equal(30, first.NextOffset);
        Assert.False(first.ActivationEvaluated); Assert.False(first.PromptApplied);
        keywordGate.Target = chat;
        var heldScan = owner.GetAsync(scanPath);
        try
        {
            await keywordGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var duplicate = await owner.GetAsync(scanPath);
            Assert.Equal(HttpStatusCode.TooManyRequests, duplicate.StatusCode);
            keywordGate.Continue.TrySetResult();
            using var complete = await heldScan;
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        }
        finally { keywordGate.Continue.TrySetResult(); using var completed = await heldScan; }
        using (var response = await owner.GetAsync(scanPath)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&offset=30&snapshot=" + first.SnapshotHash))!;
        var selected = first.Items.Concat(second.Items).Where(item => item.BookId == book).ToArray();
        Assert.Equal(36, selected.Length); Assert.All(selected, item => Assert.Equal("matched", item.Status));
        settings = await Save(settings.Version, settings.Draft with { IncludeNames = false });
        using (var response = await owner.GetAsync(scanPath + "&offset=30&snapshot=" + first.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var withoutNames = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&take=100"))!;
        Assert.Equal("no-match", Assert.Single(withoutNames.Items, item => item.BookId == book && item.Uid == 1).Status);
        Assert.NotEqual(first.SnapshotHash, withoutNames.SnapshotHash);
        settings = await Save(settings.Version, settings.Draft with { Depth = 0 });
        var noDepth = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&take=100"))!;
        Assert.All(noDepth.Items.Where(item => item.BookId == book), item => Assert.Equal("no-match", item.Status));
        // Pause within the real repeatable-read transaction, then modify settings AND book through independent HTTP writes.
        var gate = new WorldBookReadGate();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(db.Database.GetConnectionString()!).AddInterceptors(gate).Options;
        await using (var reader = new PlatformDbContext(options))
        {
            var reading = new TavernConversationRepository(reader).ReadContextAsync("tavern-http-owner", chat, 2, CancellationToken.None, new(null, personas.Version));
            try
            {
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var later = await Save(settings.Version, new(2, InsertionStrategy: "global-first"));
                using (var response = await owner.PutAsJsonAsync(booksPath + $"/{book:D}", new SaveTavernWorldBook(1, draft with { Description = "later" }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                gate.Continue.TrySetResult();
                var snapshot = (await reading)!;
                Assert.Equal(settings, snapshot.WorldBooks!.ScanSettings);
                Assert.Equal(1, Assert.Single(snapshot.WorldBooks.Books, item => item.Id == book).Version);
                var current = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&take=100"))!;
                Assert.Equal(later.Version, current.SettingsVersion);
                Assert.Equal(2, Assert.Single(current.Items.Where(item => item.BookId == book).Select(item => item.BookVersion).Distinct()));
                settings = later;
            }
            finally { gate.Continue.TrySetResult(); await reading; }
        }
        var actor = Actor("tavern-http-owner") with { TraceId = "world-scan-settings-commit-denied" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernWorldScanSettingsRepository(db).SaveAsync(actor,
            new(settings.Version, new(0, InsertionStrategy: "evenly")), DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.Equal(settings, await new TavernWorldScanSettingsRepository(db).ReadAsync(actor.Subject, CancellationToken.None));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        var competing = await Task.WhenAll(owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(settings.Version, new(3))),
            owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(settings.Version, new(4))));
        try { Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in competing) response.Dispose(); }
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "tavern.worldbook.scan-settings").ToArrayAsync();
        Assert.NotEmpty(audits); Assert.All(audits, item => Assert.Null(item.DetailJson));
    }

    private sealed class WorldKeywordReadGate : DbCommandInterceptor
    {
        public Guid Target { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int entered;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Target != Guid.Empty && command.CommandText.Contains("tavern_conversations", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(parameter => parameter.Value is Guid id && id == Target) &&
                Interlocked.Exchange(ref entered, 1) == 0)
            {
                Entered.TrySetResult();
                await Continue.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
