using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyCharacterTokens(HttpClient owner, HttpClient other, PlatformDbContext db)
    {
        const string endpoint = "/api/v1/tavern/characters";
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstDraft = new TavernCharacterDraft("Token probe A", "你好，世界", "お誕生日おめでとう", "", "👨‍👩‍👧‍👦",
            ["hello world", "你好，世界"], "hello world");
        var secondDraft = new TavernCharacterDraft("Token probe B", string.Join(' ', Enumerable.Repeat("hello world", 18)),
            "", "", "", [], "");
        using (var created = await owner.PutAsJsonAsync(PathFor(first), new SaveTavernCharacter(0, firstDraft)))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using (var created = await owner.PutAsJsonAsync(PathFor(second), new SaveTavernCharacter(0, secondDraft)))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        const string ownerSubject = "tavern-http-owner";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE tavern_characters SET cl100k_tokens = NULL, o200k_tokens = NULL
            WHERE owner_subject = {ownerSubject} AND id = {first}
            """); // Reproduce a role that already existed before the nullable count columns were added.

        async Task<TavernCharacterTokenStatistics> ReadStats(string encoding) =>
            (await owner.GetFromJsonAsync<TavernCharacterTokenStatistics>(PathFor(first) + "/token-statistics?tokenizer=" + encoding))!;
        // Expected values independently computed with tiktoken 0.14.0 using the same encoding identifiers.
        var cl100k = await ReadStats("cl100k_base");
        Assert.Equal(new TavernCharacterTokenStatistics("cl100k_base", 18, 18, 8, 2), cl100k);
        Assert.Equal(46, cl100k.Total);
        var o200k = await ReadStats("o200k_base");
        Assert.Equal(new TavernCharacterTokenStatistics("o200k_base", 14, 11, 5, 2), o200k);
        Assert.Equal(32, o200k.Total);

        async Task<TavernCharacterPage> ReadList(string options) =>
            (await owner.GetFromJsonAsync<TavernCharacterPage>(endpoint + "?search=Token%20probe&" + options))!;
        var clList = await ReadList("sort=most-tokens&take=1");
        Assert.Equal(1, clList.NextOffset);
        var clFirst = Assert.Single(clList.Items);
        Assert.Equal(first, clFirst.Id);
        Assert.Equal(46, clFirst.TokenCount);
        Assert.Equal(1L, clFirst.Version);
        Assert.Equal(second, Assert.Single((await ReadList("sort=most-tokens&take=1&offset=1")).Items).Id);
        var oFirst = Assert.Single((await ReadList("sort=most-tokens&tokenizer=o200k_base&take=1")).Items);
        Assert.Equal(second, oFirst.Id);
        Assert.Equal(39, oFirst.TokenCount);
        Assert.Equal(first, Assert.Single((await ReadList("sort=least-tokens&tokenizer=o200k_base&take=1")).Items).Id);
        Assert.Equal(46, await db.Database.SqlQuery<int?>($"""
            SELECT cl100k_tokens AS "Value" FROM tavern_characters WHERE owner_subject = {ownerSubject} AND id = {first}
            """).SingleAsync());

        using (var hidden = await other.GetAsync(PathFor(first) + "/token-statistics"))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var invalid = await owner.GetAsync(PathFor(first) + "/token-statistics?tokenizer=unknown"))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var changed = await owner.PutAsJsonAsync(PathFor(first), new SaveTavernCharacter(1, secondDraft with
        {
            Name = firstDraft.Name, Description = ""
        })))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = Assert.Single((await ReadList("sort=least-tokens&take=1")).Items);
        Assert.Equal(first, updated.Id);
        Assert.Equal(3, updated.TokenCount);
        Assert.Equal(2L, updated.Version);
    }
}
