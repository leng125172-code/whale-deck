using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyCharacterWorldBooks(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        const string library = "/api/v1/tavern/worldbooks";
        var character = Guid.NewGuid();
        var path = $"/api/v1/tavern/characters/{character:D}";
        var endpoint = path + "/embedded-worldbook";
        var input = "{\"spec\":\"chara_card_v2\",\"spec_version\":\"2.0\",\"data\":{\"name\":\"内嵌卡片\",\"description\":\"\",\"personality\":\"\",\"scenario\":\"\",\"first_mes\":\"\",\"mes_example\":\"\",\"extensions\":{\"custom\":true},\"character_book\":" + TavernCharacterBookTests.Book + "}}";
        using (var response = await owner.PutAsync(path + "/card?expectedVersion=0", new StringContent(input, Encoding.UTF8, "application/json")))
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var original = (await owner.GetFromJsonAsync<TavernCharacter>(path))!;
        var before = (await owner.GetFromJsonAsync<TavernWorldBookPage>(library + "?take=100"))!;
        Assert.Equal(63, before.Items.Length);
        var preview = (await owner.GetFromJsonAsync<TavernEmbeddedWorldBookPreview>(endpoint))!;
        Assert.True(preview.HasEmbeddedBook); Assert.Equal(2, preview.Entries); Assert.Equal("内嵌书", preview.Name);
        Assert.Equal(1, preview.CharacterVersion); Assert.Equal(0, preview.BindingVersion);
        Assert.Equal(before.Items.Length, (await owner.GetFromJsonAsync<TavernWorldBookPage>(library + "?take=100"))!.Items.Length);
        using (var response = await owner.GetAsync(endpoint)) Assert.True(response.Headers.CacheControl!.NoStore);
        using (var response = await anonymous.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await other.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var newId = Guid.NewGuid();
        var command = new ExtractTavernCharacterWorldBook(1, 0, newId, "独立私有世界书");
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(command) })
        { request.Headers.Add("Origin", "http://outside.example"); using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single();
        owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PostAsJsonAsync(endpoint, command); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        var deniedCsrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", denied.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, deniedCsrf.Token);
            using var response = await denied.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var additional = before.Items[0].Id;
        var bindingPath = library + $"/bindings/character/{character:D}";
        using (var response = await owner.PutAsJsonAsync(bindingPath, new SaveTavernWorldBookBinding(0, 1, [additional], additional)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(endpoint, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        command = command with { BindingVersion = 1 };
        using (var response = await owner.PostAsJsonAsync(endpoint, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            var result = (await response.Content.ReadFromJsonAsync<TavernExtractedWorldBook>())!;
            Assert.Equal(newId, result.BookId); Assert.Equal(2, result.BindingVersion); Assert.Equal(1, result.CharacterVersion);
        }
        var binding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!;
        Assert.Equal([additional, newId], binding.BookIds); Assert.Equal(newId, binding.PrimaryBookId);
        var book = (await owner.GetFromJsonAsync<TavernWorldBook>($"{library}/{newId:D}"))!;
        Assert.Equal("独立私有世界书", book.Draft.Name); Assert.Equal(2, book.Draft.Entries!.Length);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize((await owner.GetFromJsonAsync<TavernCharacter>(path))!));
        using (var response = await owner.PostAsJsonAsync(endpoint, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(64, (await owner.GetFromJsonAsync<TavernWorldBookPage>(library + "?take=100"))!.Items.Length);
        await AssertAllFormats("独立私有世界书", "原正文");
        var gate = new CardWorldBookReadGate();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(db.Database.GetConnectionString()!).AddInterceptors(gate).Options;
        await using (var reader = new PlatformDbContext(options))
        {
            var reading = new TavernCharacterRepository(reader).FindCardAsync("tavern-http-owner", character, false, CancellationToken.None);
            try
            {
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var response = await owner.PutAsJsonAsync($"{library}/{newId:D}", new SaveTavernWorldBook(1, book.Draft with
                { Entries = book.Draft.Entries.Select(entry => entry.Uid == 8 ? entry with { Content = "新保存正文" } : entry).ToArray() })))
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using (var response = await owner.PutAsJsonAsync(bindingPath, new SaveTavernWorldBookBinding(2, 1, binding.BookIds, additional)))
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                gate.Continue.TrySetResult();
                var snapshot = (await reading)!;
                Assert.True(snapshot.WorldBookBindingKnown); Assert.Equal(newId, snapshot.PrimaryWorldBook!.Id);
                Assert.Equal(1, snapshot.PrimaryWorldBook.Version);
                Assert.Equal("原正文", snapshot.PrimaryWorldBook.Draft.Entries!.Single(entry => entry.Uid == 8).Content);
                var current = (await new TavernCharacterRepository(reader).FindCardAsync("tavern-http-owner", character, false, CancellationToken.None))!;
                Assert.Equal(additional, current.PrimaryWorldBook!.Id);
                using var restored = await owner.PutAsJsonAsync(bindingPath, new SaveTavernWorldBookBinding(3, 1, binding.BookIds, newId));
                Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            }
            finally { gate.Continue.TrySetResult(); await reading; }
        }
        await AssertAllFormats("独立私有世界书", "新保存正文");
        var copied = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + "/copies", new CopyTavernCharacter(copied, 1, "带世界书的副本")))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var copiedPath = $"/api/v1/tavern/characters/{copied:D}";
        var copiedBinding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(library + $"/bindings/character/{copied:D}"))!;
        Assert.Equal([additional, newId], copiedBinding.BookIds); Assert.Equal(newId, copiedBinding.PrimaryBookId);
        Assert.Equal(1, copiedBinding.Version);
        using (var copiedCard = JsonDocument.Parse(await owner.GetByteArrayAsync(copiedPath + "/card")))
            Assert.Equal("独立私有世界书", copiedCard.RootElement.GetProperty("data").GetProperty("character_book").GetProperty("name").GetString());
        // Exported cards carry portable content, never private resource IDs or binding authority.
        var imported = Guid.NewGuid();
        using (var content = new ByteArrayContent(await owner.GetByteArrayAsync(path + "/card")))
        {
            content.Headers.ContentType = new("application/json");
            using var response = await owner.PutAsync($"/api/v1/tavern/characters/{imported:D}/card?expectedVersion=0", content);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var importedPreview = (await owner.GetFromJsonAsync<TavernEmbeddedWorldBookPreview>($"/api/v1/tavern/characters/{imported:D}/embedded-worldbook"))!;
        Assert.True(importedPreview.HasEmbeddedBook); Assert.Null(importedPreview.PrimaryBookId); Assert.Equal(0, importedPreview.BindingVersion);
        using (var response = await owner.PostAsJsonAsync($"/api/v1/tavern/characters/{imported:D}/embedded-worldbook",
            new ExtractTavernCharacterWorldBook(1, 0, Guid.NewGuid(), "配额不足"))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null((await owner.GetFromJsonAsync<TavernWorldBookBinding>(library + $"/bindings/character/{imported:D}"))!.PrimaryBookId);
        using (var response = await owner.DeleteAsync($"{library}/{newId:D}?expectedVersion=2")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var output = JsonDocument.Parse(await owner.GetByteArrayAsync(path + "/card")))
            Assert.False(output.RootElement.GetProperty("data").TryGetProperty("character_book", out _));
        binding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!;
        Assert.Equal([additional], binding.BookIds); Assert.Null(binding.PrimaryBookId);
        var afterCascade = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(library + $"/bindings/character/{copied:D}"))!;
        Assert.Equal([additional], afterCascade.BookIds); Assert.Null(afterCascade.PrimaryBookId);
        using (var copiedCard = JsonDocument.Parse(await owner.GetByteArrayAsync(copiedPath + "/card")))
            Assert.False(copiedCard.RootElement.GetProperty("data").TryGetProperty("character_book", out _));
        // A failed final authorization rolls back both created content and the replacement primary.
        var refusedId = Guid.NewGuid();
        var actor = Actor("tavern-http-owner") with { TraceId = "character-worldbook-final-denial" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernCharacterWorldBookRepository(db).ExtractAsync(actor, character,
            new(1, binding.Version, refusedId, "必须回滚"), DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        using (var response = await owner.GetAsync($"{library}/{refusedId:D}")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        Assert.Equal(binding.Version, (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.Version);
        var stored = (await new TavernCharacterRepository(db).FindCardAsync(actor.Subject, character, true, CancellationToken.None))!;
        var refusedCopy = Guid.NewGuid();
        var copyActor = actor with { TraceId = "character-copy-final-denial" };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernCharacterRepository(db).CreateAsync(copyActor, refusedCopy,
            stored.Character.Draft with { Name = "不得提交的副本" }, DateTimeOffset.UtcNow, "tavern.character.copy", CancellationToken.None,
            new(stored.SourceJson, stored.Image, stored.AssetArchive, true), stored.Character.Organization, stored.CopySource, Refuse));
        using (var response = await owner.GetAsync($"/api/v1/tavern/characters/{refusedCopy:D}")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == copyActor.TraceId));
        var emptyCopy = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + "/copies", new CopyTavernCharacter(emptyCopy, 1, "不复活旧内嵌书"))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var emptyCopyBinding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(library + $"/bindings/character/{emptyCopy:D}"))!;
        Assert.Equal([additional], emptyCopyBinding.BookIds); Assert.Null(emptyCopyBinding.PrimaryBookId);
        using (var copiedCard = JsonDocument.Parse(await owner.GetByteArrayAsync($"/api/v1/tavern/characters/{emptyCopy:D}/card")))
            Assert.False(copiedCard.RootElement.GetProperty("data").TryGetProperty("character_book", out _));
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacter(1, original.Draft with { Description = "角色期间已编辑" }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(endpoint, new ExtractTavernCharacterWorldBook(1, binding.Version, Guid.NewGuid(), "旧角色版本"))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(endpoint, new ExtractTavernCharacterWorldBook(2, binding.Version, newId, "已删除ID不能重用"))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var races = await Task.WhenAll(owner.PostAsJsonAsync(endpoint, new ExtractTavernCharacterWorldBook(2, binding.Version, Guid.NewGuid(), "并发一")),
            owner.PostAsJsonAsync(endpoint, new ExtractTavernCharacterWorldBook(2, binding.Version, Guid.NewGuid(), "并发二")));
        try
        {
            Assert.Single(races, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(races, response => response.StatusCode == HttpStatusCode.Conflict);
            var winner = (await races.Single(response => response.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<TavernExtractedWorldBook>())!;
            using var deleted = await owner.DeleteAsync($"{library}/{winner.BookId:D}?expectedVersion=1");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        finally { foreach (var response in races) response.Dispose(); }
        // Existing saved content remains usable after a transfer grant is removed.
        // Storage fixture represents an earlier authorized import; actual requests use a use-only BFF session.
        var useOnlyId = Guid.NewGuid();
        using (var document = JsonDocument.Parse(input))
        {
            var parsed = TavernCharacterCard.Read(document.RootElement);
            await new TavernCharacterRepository(db).CreateAsync(Actor("tavern-http-other"), useOnlyId, parsed.Draft,
                DateTimeOffset.UtcNow, "tavern.character.import", CancellationToken.None, new(parsed.SourceJson, null, null, false));
        }
        var useOnlyPath = $"/api/v1/tavern/characters/{useOnlyId:D}";
        using (var response = await other.GetAsync(useOnlyPath + "/embedded-worldbook")) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var useOnlyCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Post, useOnlyPath + "/embedded-worldbook")
        { Content = JsonContent.Create(new ExtractTavernCharacterWorldBook(1, 0, Guid.NewGuid(), "只用权限的内嵌书")) })
        {
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, useOnlyCsrf.Token);
            using var response = await other.SendAsync(request); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var response = await other.GetAsync(useOnlyPath + "/card")) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync(useOnlyPath + "/embedded-worldbook")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "tavern.worldbook.extract").ToArrayAsync();
        Assert.Contains(audits, row => row.ActorSubject == "tavern-http-owner"); Assert.Contains(audits, row => row.ActorSubject == "tavern-http-other");
        Assert.All(audits, row => { Assert.Null(row.DetailJson); Assert.Equal("tavern-worldbook", row.TargetType); });

        async Task AssertAllFormats(string name, string content)
        {
            var png = PngChunks(await owner.GetByteArrayAsync(path + "/card.png"));
            var encoded = Encoding.ASCII.GetString(png.Single(chunk => chunk.Type == "tEXt").Payload);
            var charx = ReadCharx(await owner.GetByteArrayAsync(path + "/card.charx"));
            foreach (var bytes in new[] { await owner.GetByteArrayAsync(path + "/card"), Convert.FromBase64String(encoded[6..]), charx["card.json"] })
            {
                using var card = JsonDocument.Parse(bytes);
                var data = card.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("extensions").GetProperty("custom").GetBoolean());
                var embedded = data.GetProperty("character_book");
                Assert.Equal(name, embedded.GetProperty("name").GetString());
                Assert.Equal(2, embedded.GetProperty("entries").GetArrayLength());
                var entry = embedded.GetProperty("entries").EnumerateArray().Single(item => item.GetProperty("id").GetInt32() == 8);
                Assert.Equal(content, entry.GetProperty("content").GetString()); Assert.Equal(17, entry.GetProperty("priority").GetInt32());
                Assert.True(entry.GetProperty("extensions").GetProperty("vendor").GetProperty("entry").GetBoolean());
                Assert.DoesNotContain(newId.ToString("D"), Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
                _ = TavernCharacterCard.Read(card.RootElement);
            }
        }
    }

    private sealed class CardWorldBookReadGate : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int entered;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("tavern_worldbooks", StringComparison.Ordinal) && command.CommandText.Contains("draft_json", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref entered, 1) == 0)
            {
                Entered.TrySetResult(); await Continue.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
