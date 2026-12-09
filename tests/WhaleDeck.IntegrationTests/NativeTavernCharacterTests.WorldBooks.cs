using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyWorldBooks(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        const string endpoint = "/api/v1/tavern/worldbooks";
        const string subject = "tavern-http-owner";
        var id = Guid.NewGuid(); var path = endpoint + "/" + id.ToString("D");
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
            using (var response = await client.GetAsync(endpoint)) Assert.Equal(status, response.StatusCode);
        var entry = new TavernWorldEntry(4, ["港湾"], ["晨风"], "码头", "海湾世界书正文", true, true);
        var draft = new TavernWorldBookDraft("湾岸_%\\资料", "保存说明", [entry]);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(0, draft)))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal(1, (await response.Content.ReadFromJsonAsync<TavernWorldBook>())!.Version); }
        using (var response = await other.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.GetAsync(path)) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore); }
        using (var response = await other.PutAsJsonAsync(path, new SaveTavernWorldBook(0, draft with { Name = "另一个账号的世界书" })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // The same opaque ID grants no shared authority.
        var page = (await owner.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?search=" + Uri.EscapeDataString("_%\\") + "&take=1"))!;
        Assert.Equal(id, Assert.Single(page.Items).Id); Assert.Null(page.NextOffset);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new SaveTavernWorldBook(1, draft)) })
        {
            request.Headers.Add("Origin", "http://outside.example"); using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new SaveTavernWorldBook(1, draft)) })
        {
            request.Headers.Add("Origin", denied.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, csrf.Token);
            using var response = await denied.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        const string imported = """
            {"name":"导入名称","scan_depth":8,"vendor":{"preserved":true},"entries":{
            "7":{"uid":7,"key":["海湾"],"comment":"先导入的条目","content":"Imported seven","displayIndex":1,"probability":37},
            "2":{"uid":2,"key":["灯塔"],"content":"Imported two","displayIndex":0,"vectorized":true}}}
            """;
        using (var content = new StringContent(imported, Encoding.UTF8, "application/json"))
        using (var response = await owner.PutAsync(path + "/import?expectedVersion=1", content))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal([2, 7], (await response.Content.ReadFromJsonAsync<TavernWorldBook>())!.Draft.Entries!.Select(item => item.Uid)); }
        var current = (await owner.GetFromJsonAsync<TavernWorldBook>(path))!;
        Assert.Equal("导入名称", current.Draft.Name);
        using (var response = await owner.GetAsync(path + "/export?expectedVersion=2"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
            Assert.Contains(id.ToString("D"), response.Content.Headers.ContentDisposition!.ToString(), StringComparison.Ordinal);
            using var exported = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(8, exported.RootElement.GetProperty("scan_depth").GetInt32());
            Assert.True(exported.RootElement.GetProperty("vendor").GetProperty("preserved").GetBoolean());
            Assert.Equal(37, exported.RootElement.GetProperty("entries").GetProperty("7").GetProperty("probability").GetInt32());
        }
        using (var response = await owner.GetAsync(path + "/export?expectedVersion=1")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await other.GetAsync(path + "/export?expectedVersion=2")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var invalid = new StringContent("{\"entries\":{\"0\":{\"uid\":1}}}", Encoding.UTF8, "application/json"))
        using (var response = await owner.PutAsync(path + "/import?expectedVersion=2&name=Invalid", invalid)) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(2, draft with { Entries = [entry, entry] }))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2, (await owner.GetFromJsonAsync<TavernWorldBook>(path))!.Version);
        using (var request = new HttpRequestMessage(HttpMethod.Put, path + "/import?expectedVersion=2&name=Oversize")
        { Content = new ByteArrayContent(new byte[TavernWorldBooks.MaximumBytes + 1]) })
        {
            request.Content.Headers.ContentType = new("application/json"); request.Headers.ExpectContinue = true;
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        var competing = await Task.WhenAll(owner.PutAsJsonAsync(path, new SaveTavernWorldBook(2, current.Draft with { Description = "One wins" })),
            owner.PutAsJsonAsync(path, new SaveTavernWorldBook(2, current.Draft with { Description = "Other wins" })));
        try { Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in competing) response.Dispose(); }
        current = (await owner.GetFromJsonAsync<TavernWorldBook>(path))!;
        var repository = new TavernWorldBookRepository(db);
        var actor = Actor(subject) with { TraceId = "worldbook-commit-denied" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveAsync(actor, id, new(current.Version, draft), "save", DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.ExportAsync(actor, id, current.Version, DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.DeleteAsync(actor, id, current.Version, DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        var after = (await owner.GetFromJsonAsync<TavernWorldBook>(path))!;
        Assert.Equal(current.Version, after.Version); Assert.Equal(JsonSerializer.Serialize(current.Draft), JsonSerializer.Serialize(after.Draft));
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=" + current.Version)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=" + current.Version)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.GetAsync(path)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("{}", await db.Database.SqlQuery<string>($"SELECT draft_json::text AS \"Value\" FROM tavern_worldbooks WHERE owner_subject={subject} AND id={id}").SingleAsync());
        // The owner budget row serializes even the first competing creates; no count-then-insert overshoot.
        for (var index = 0; index < TavernWorldBooks.MaximumBooks - 1; index++)
            using (var response = await owner.PutAsJsonAsync(endpoint + "/" + Guid.NewGuid().ToString("D"), new SaveTavernWorldBook(0, new("Quota " + index, "", []))))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var lastId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        var quota = await Task.WhenAll(owner.PutAsJsonAsync(endpoint + "/" + lastId.ToString("D"), new SaveTavernWorldBook(0, draft)),
            owner.PutAsJsonAsync(endpoint + "/" + secondId.ToString("D"), new SaveTavernWorldBook(0, draft)));
        Guid winner;
        try { Assert.Single(quota, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(quota, response => response.StatusCode == HttpStatusCode.Conflict); winner = quota[0].StatusCode == HttpStatusCode.OK ? lastId : secondId; }
        finally { foreach (var response in quota) response.Dispose(); }
        var quotaPage = (await owner.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?take=100"))!;
        Assert.Equal(TavernWorldBooks.MaximumBooks, quotaPage.Items.Length); Assert.Null(quotaPage.NextOffset);
        var firstPage = (await owner.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?take=30"))!; Assert.Equal(30, firstPage.Items.Length); Assert.Equal(30, firstPage.NextOffset);
        var nextPage = (await owner.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?take=30&offset=30"))!; Assert.Empty(firstPage.Items.Select(item => item.Id).Intersect(nextPage.Items.Select(item => item.Id)));
        using (var response = await owner.DeleteAsync(endpoint + "/" + winner.ToString("D") + "?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(endpoint + "/" + Guid.NewGuid().ToString("D"), new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == "tavern-http-owner" && row.Action.StartsWith("tavern.worldbook.")).ToArrayAsync();
        Assert.Contains(audit, row => row.Action == "tavern.worldbook.import"); Assert.Contains(audit, row => row.Action == "tavern.worldbook.export"); Assert.Contains(audit, row => row.Action == "tavern.worldbook.delete");
        Assert.All(audit, row => { Assert.Null(row.DetailJson); Assert.Equal("tavern-worldbook", row.TargetType); Assert.True(Guid.TryParse(row.TargetId, out _)); });
    }
}
