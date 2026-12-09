using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static readonly string[] FilterAvatarNames = ["avatar-stem"];
    private static readonly string[] FilterImportedTags = ["upstream-tag-id"];
    private static readonly string[] FilterQuietTriggers = ["quiet"];
    private static async Task VerifyWorldFilters(HttpClient owner, HttpClient peer, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        const string subject = "tavern-http-owner", books = "/api/v1/tavern/worldbooks", characters = "/api/v1/tavern/characters";
        const string a = "world-filter-A", b = "world-filter-B";
        // The preceding quota scenario intentionally leaves this synthetic owner full. Release one of its empty fixtures through the API.
        var quota = (await owner.GetFromJsonAsync<TavernWorldBookPage>(books + "?take=100"))!;
        var emptyQuota = quota.Items.First(item => item.Name.StartsWith("Quota ", StringComparison.Ordinal) && item.Entries == 0);
        using (var response = await owner.DeleteAsync($"{books}/{emptyQuota.Id:D}?expectedVersion={emptyQuota.Version}")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var role = Guid.NewGuid(); var second = Guid.NewGuid(); var foreign = Guid.NewGuid(); var chat = Guid.NewGuid(); var bookId = Guid.NewGuid();
        async Task CreateRole(HttpClient client, Guid id, string tag)
        {
            using var created = await client.PutAsJsonAsync($"{characters}/{id:D}", new SaveTavernCharacter(0, new("filter-role", "", "", "", "", [], "")));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var tagged = await client.PutAsJsonAsync($"{characters}/{id:D}/organization", new { expectedVersion = 1, favorite = false, tags = new[] { tag } });
            Assert.Equal(HttpStatusCode.OK, tagged.StatusCode);
        }
        await CreateRole(owner, role, a); await CreateRole(owner, second, b); await CreateRole(peer, foreign, a);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(role, "filter-chat"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = JsonSerializer.SerializeToElement(new { future = "preserved", characterFilter = new { names = FilterAvatarNames, tags = FilterImportedTags } });
        var unknown = TavernWorldFilters.Write(null, new(5, false, [foreign], []), []);
        var entries = Enumerable.Range(0, 8).Select(uid => new TavernWorldEntry(uid, [], [], "filter-entry-" + uid, "FILTER_BODY_NOT_IN_SCAN", Constant: true)).ToArray();
        entries[2] = entries[2] with { Source = JsonSerializer.SerializeToElement(new { triggers = FilterQuietTriggers }) };
        entries[3] = entries[3] with { Source = raw };
        entries[5] = entries[5] with { Source = unknown };
        entries[6] = entries[6] with { Source = JsonSerializer.SerializeToElement(new { triggers = "normal" }) };
        entries[7] = entries[7] with { Enabled = false, Source = raw };
        var draft = new TavernWorldBookDraft("filter-book", "", entries);
        var path = $"{books}/{bookId:D}";
        async Task<TavernWorldBook> Save(long version, TavernWorldBookDraft value, TavernWorldFilterBinding[]? bindings = null)
        {
            using var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(version, value, bindings));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernWorldBook>())!;
        }
        var saved = await Save(0, draft, [new(0, false, [role], [a]), new(1, false, [second], []), new(4, false, [], [b])]);
        static TavernWorldLocalFilter Filter(TavernWorldBook value, int uid)
        {
            Assert.True(TavernWorldFilters.TryRead(value.Draft.Entries!.Single(entry => entry.Uid == uid).Source, out var parsed));
            return parsed!;
        }
        var aid = Assert.Single(Filter(saved, 0).TagIds); var bid = Assert.Single(Filter(saved, 4).TagIds);
        Assert.NotEqual(aid, bid);
        using (var response = await owner.PutAsJsonAsync($"{books}/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 1, [bookId]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scan = $"/api/v1/ai/conversations/{chat:D}/worldbook-scan?expectedVersion=1&take=100";
        async Task<TavernWorldKeywordScanResult> Inspect(string extra = "")
        {
            using var response = await owner.GetAsync(scan + extra);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.DoesNotContain("FILTER_BODY_NOT_IN_SCAN", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            return (await response.Content.ReadFromJsonAsync<TavernWorldKeywordScanResult>())!;
        }
        string[] Decisions(TavernWorldKeywordScanResult value) => value.Items.Where(item => item.BookId == bookId).OrderBy(item => item.Uid).Select(item => item.Status).ToArray();
        var first = await Inspect();
        Assert.Equal(["constant", "character-filtered", "generation-filtered", "requires-filter-mapping", "tag-filtered", "requires-filter-mapping", "invalid-filter", "disabled"], Decisions(first));
        var quiet = await Inspect("&generationMode=quiet");
        Assert.Equal("constant", Decisions(quiet)[2]); Assert.Equal("quiet", quiet.GenerationMode); Assert.NotEqual(first.SnapshotHash, quiet.SnapshotHash);
        using (var response = await owner.GetAsync(scan + "&generationMode=quiet&snapshot=" + first.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.GetAsync(scan + "&generationMode=invalid")) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        const string resolve = books + "/tag-references/resolve";
        const string resolveRoles = books + "/character-references/resolve";
        using (var response = await owner.PostAsJsonAsync(resolveRoles, new[] { role, second, foreign }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            var resolved = (await response.Content.ReadFromJsonAsync<TavernWorldCharacterReference[]>())!;
            Assert.Equal(2, resolved.Length); Assert.All(resolved, row => { Assert.True(row.Available); Assert.Equal("filter-role", row.Name); });
            Assert.DoesNotContain(resolved, row => row.Id == foreign);
        }
        using (var response = await peer.PostAsJsonAsync(resolveRoles, new[] { role, second }))
            Assert.Empty((await response.Content.ReadFromJsonAsync<TavernWorldCharacterReference[]>())!);
        var deniedCsrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        var ownerCsrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).ToArray();
        Assert.True(owner.DefaultRequestHeaders.Remove(CsrfHeader));
        try
        {
            // The production AutoValidateAntiforgeryToken filter rejects the authenticated,
            // same-origin request with 400. Permission denial remains a separate 403 path.
            foreach (var endpoint in new[] { resolve, resolveRoles })
                using (var response = await owner.PostAsJsonAsync(endpoint, new[] { role }))
                    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, ownerCsrf); }
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, resolve) { Content = JsonContent.Create(new[] { aid }) };
            request.Headers.Add("Origin", owner.BaseAddress!.GetLeftPart(UriPartial.Authority));
            if (client == denied) request.Headers.Add(CsrfHeader, deniedCsrf.Token);
            using var response = await client.SendAsync(request); Assert.Equal(status, response.StatusCode);
        }
        using (var response = await peer.PostAsJsonAsync(resolve, new[] { aid, bid }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Empty((await response.Content.ReadFromJsonAsync<TavernWorldTagReference[]>())!);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Post, resolve) { Content = JsonContent.Create(new[] { aid }) })
        {
            request.Headers.Add("Origin", "http://outside.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await owner.PostAsJsonAsync(resolve, Enumerable.Range(0, 65).Select(_ => Guid.NewGuid()).ToArray())) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var registryBefore = await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_world_tag_references WHERE owner_subject={subject}").SingleAsync();
        foreach (var binding in new[] { new TavernWorldFilterBinding(0, false, [foreign], []), new(0, false, [], ["not-in-catalog"]), new(0, false, [], [], TagIds: [Guid.NewGuid()]) })
            using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(saved.Version, saved.Draft, [binding]))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(saved.Version, (await owner.GetFromJsonAsync<TavernWorldBook>(path))!.Version);
        Assert.Equal(registryBefore, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_world_tag_references WHERE owner_subject={subject}").SingleAsync());
        saved = await Save(saved.Version, saved.Draft, [new(3, false, [role], [a], true)]);
        Assert.Equal("preserved", saved.Draft.Entries![3].Source!.Value.GetProperty("future").GetString());
        Assert.Equal("avatar-stem", saved.Draft.Entries[3].Source!.Value.GetProperty("characterFilter").GetProperty("names")[0].GetString());
        Assert.Equal("constant", Decisions(await Inspect())[3]);
        using (var response = await owner.PostAsJsonAsync(characters + "/tags/change", new ChangeTavernLibraryTag(a, b, null))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var merged = await Inspect(); Assert.Equal("constant", Decisions(merged)[0]); Assert.Equal("constant", Decisions(merged)[4]);
        Assert.NotEqual(first.SnapshotHash, merged.SnapshotHash);
        using (var response = await owner.PostAsJsonAsync(resolve, new[] { aid, bid }))
        {
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.All((await response.Content.ReadFromJsonAsync<TavernWorldTagReference[]>())!, row => { Assert.True(row.Active); Assert.Equal(b, row.Name); });
        }
        Assert.Contains(a, (await peer.GetFromJsonAsync<TavernCharacter>($"{characters}/{foreign:D}"))!.Organization!.Tags);
        // Read role tags before the gate; delete roles' tags and both registry aliases atomically while this RR snapshot is held.
        var gate = new WorldBookReadGate();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(db.Database.GetConnectionString()!).AddInterceptors(gate).Options;
        await using (var reader = new PlatformDbContext(options))
        {
            var reading = new TavernConversationRepository(reader).ReadContextAsync(subject, chat, 1, CancellationToken.None);
            try
            {
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                using (var response = await owner.PostAsJsonAsync(characters + "/tags/change", new ChangeTavernLibraryTag(b, null, null))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                gate.Continue.TrySetResult();
                var old = (await reading)!;
                Assert.Contains(aid, old.WorldFilters!.CurrentTagIds); Assert.Contains(bid, old.WorldFilters.CurrentTagIds);
                var current = (await new TavernConversationRepository(db).ReadContextAsync(subject, chat, 1, CancellationToken.None))!;
                Assert.DoesNotContain(aid, current.WorldFilters!.CurrentTagIds); Assert.DoesNotContain(bid, current.WorldFilters.CurrentTagIds);
                Assert.Contains(aid, current.WorldFilters.KnownTagIds); Assert.NotEqual(old.WorldFilters.ReferenceHash, current.WorldFilters.ReferenceHash);
            }
            finally { gate.Continue.TrySetResult(); await reading; }
        }
        Assert.Equal("tag-filtered", Decisions(await Inspect())[0]);
        using (var response = await owner.GetAsync(scan + "&offset=1&snapshot=" + merged.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(resolve, new[] { aid, bid }))
            Assert.All((await response.Content.ReadFromJsonAsync<TavernWorldTagReference[]>())!, row => { Assert.False(row.Active); Assert.Null(row.Name); });
        var currentRole = (await owner.GetFromJsonAsync<TavernCharacter>($"{characters}/{role:D}"))!;
        using (var response = await owner.PutAsJsonAsync($"{characters}/{role:D}/organization", new { expectedVersion = currentRole.Version, favorite = false, tags = new[] { b, "world-filter-rollback" } })) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        saved = await Save(saved.Version, saved.Draft with { Entries = [.. saved.Draft.Entries!, new(8, [], [], "new-label", "", Constant: true)] }, [new(8, false, [], [b])]);
        var recreated = Assert.Single(Filter(saved, 8).TagIds);
        Assert.NotEqual(aid, recreated); Assert.NotEqual(bid, recreated);
        var afterRecreate = Decisions(await Inspect()); Assert.Equal("tag-filtered", afterRecreate[0]); Assert.Equal("tag-filtered", afterRecreate[4]); Assert.Equal("constant", afterRecreate[8]);
        // Editing another condition explicitly retains the old ID; a reused label must not silently replace it.
        saved = await Save(saved.Version, saved.Draft, [new(0, false, [role], [], TagIds: [aid])]);
        Assert.Equal(aid, Assert.Single(Filter(saved, 0).TagIds)); Assert.Equal("tag-filtered", Decisions(await Inspect())[0]);
        var actor = Actor(subject) with { TraceId = "world-filter-precommit-denied" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernWorldBookRepository(db).SaveAsync(actor, bookId,
            new(saved.Version, saved.Draft, [new(8, false, [], ["world-filter-rollback"])]), "save", DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.Equal(saved.Version, (await owner.GetFromJsonAsync<TavernWorldBook>(path))!.Version);
        Assert.False(await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM tavern_world_tag_references WHERE owner_subject={subject} AND name='world-filter-rollback') AS \"Value\"").SingleAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernCharacterRepository(db).ChangeTagAsync(actor, b, "world-filter-denied", null, DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.Contains(b, (await owner.GetFromJsonAsync<TavernCharacter>($"{characters}/{role:D}"))!.Organization!.Tags);
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(row => row.TraceId == actor.TraceId));
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "tavern.library.tag-reference-change").ToArrayAsync();
        Assert.NotEmpty(audits); Assert.All(audits, row => Assert.Null(row.DetailJson));
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=" + saved.Version)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
