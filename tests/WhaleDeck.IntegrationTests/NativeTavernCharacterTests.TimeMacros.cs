using System.Globalization;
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
    private static async Task VerifyTimeMacroOperations(HttpClient owner, HttpClient other, HttpClient anonymous,
        HttpClient denied, PlatformDbContext db, TimeMacroClock clock)
    {
        var captured = DateTimeOffset.Parse("2024-03-10T06:59:59.123Z", CultureInfo.InvariantCulture);
        clock.SetWall(captured);
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{chat:D}";
        const string preferences = "&timeZoneId=America%2FNew_York&locale=en-US";
        var prompts = (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!;
        const string raw = "{{isotime}}|{{datetimeformat HH:mm:ss.SSS}}|{{idle_duration}}|{{lastMessage}}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("time role", "{{isodate}} {{isotime}}", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(prompts.Version,
            TavernPrompts.Empty.Draft with { Auxiliary = raw }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = Enumerable.Range(0, 16).Select(index => new TavernWorldEntry(index, ["{{isotime}}"], [],
            "time " + index, "PRIVATE_TIME_WORLD_BODY")).ToArray();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}",
            new SaveTavernWorldBook(0, new("time book", "", entries)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var header = JsonSerializer.Serialize(new { chat_metadata = new { whaledeck = new { worldbook_ids = new[] { book } } } });
        var archive = header + "\n" +
            "{\"is_user\":true,\"mes\":\"excluded user\",\"send_date\":\"2024-03-10T05:59:59.123Z\",\"extra\":{\"isSmallSys\":true}}\n" +
            "{\"is_user\":false,\"mes\":\"01:59 {{isotime}}\",\"send_date\":\"2024-03-10T06:59:58Z\"}\n";
        using (var response = await owner.PutAsync(path + $"/archive.jsonl?characterId={role:D}",
            new StringContent(archive, Encoding.UTF8, "application/x-ndjson"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var before = await owner.GetByteArrayAsync(path + "/archive.jsonl?expectedVersion=1");
        var audit = await db.AuditEvents.CountAsync();
        clock.ResetReads();
        var context = (await owner.GetFromJsonAsync<TavernContextInspection>(path + "/context?expectedVersion=1" + preferences + "&now=1900-01-01"))!;
        Assert.Equal(1, clock.Reads);
        Assert.Equal(captured, context.MacroTime!.Now);
        Assert.Equal("America/New_York", context.MacroTime.TimeZoneId);
        Assert.Equal("en", context.MacroTime.Locale);
        Assert.Equal(TavernIdentityMacros.Profile, context.MacroProfile);
        Assert.Equal("2024-03-10 01:59", Assert.Single(context.Items, item => item.Kind == "character.description").Content);
        Assert.Equal("01:59|01:59:59.123|an hour|01:59 01:59", Assert.Single(context.Items, item => item.Kind == "prompt.auxiliary").Content);
        Assert.Equal("01:59 {{isotime}}", Assert.Single(context.Items, item => item.Kind == "history").Content);
        Assert.DoesNotContain(context.Items, item => item.Content == "excluded user");
        var scan = path + "/worldbook-scan?expectedVersion=1" + preferences;
        clock.ResetReads();
        var first = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scan + "&take=3"))!;
        Assert.Equal(1, clock.Reads); Assert.Equal(captured, first.MacroTime!.Now);
        Assert.All(first.Items.Where(item => item.BookId == book), item => Assert.Equal("matched", item.Status));
        Assert.DoesNotContain("PRIVATE_TIME_WORLD_BODY", JsonSerializer.Serialize(first), StringComparison.Ordinal);
        // Advancing the server wall clock must not refresh or recompute a page.
        clock.AdvanceWall(TimeSpan.FromHours(3)); clock.ResetReads();
        for (var offset = 3; offset < first.Entries; offset += 3)
        {
            var page = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scan + $"&take=3&offset={offset}&snapshot={first.SnapshotHash}"))!;
            Assert.Equal(first.SnapshotHash, page.SnapshotHash); Assert.Equal(first.MacroTime, page.MacroTime);
            Assert.All(page.Items.Where(item => item.BookId == book), item => Assert.Equal("matched", item.Status));
        }
        Assert.Equal(0, clock.Reads);
        using (var response = await owner.GetAsync(scan.Replace("en-US", "zh-cn", StringComparison.Ordinal) + "&snapshot=" + first.SnapshotHash))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        foreach (var (client, expected) in new[] { (other, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var response = await client.GetAsync(scan + "&snapshot=" + first.SnapshotHash);
            Assert.Equal(expected, response.StatusCode);
            Assert.DoesNotContain("PRIVATE_TIME_WORLD_BODY", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        using (var response = await owner.GetAsync(path + "/context?expectedVersion=1&timeZoneId=..%2Fprivate&locale=en"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("TAVERN_TIME_INVALID", problem.RootElement.GetProperty("code").GetString());
        }
        using (var response = await owner.GetAsync(path + "/context?expectedVersion=1&locale=en%3Cscript%3E")) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(audit, await db.AuditEvents.CountAsync());
        Assert.Equal(before, await owner.GetByteArrayAsync(path + "/archive.jsonl?expectedVersion=1"));
        var later = (await owner.GetFromJsonAsync<TavernContextInspection>(path + "/context?expectedVersion=1" + preferences))!;
        Assert.NotEqual(context.SnapshotHash, later.SnapshotHash);
        Assert.Equal(clock.Now, later.MacroTime!.Now);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}",
            new SaveTavernWorldBook(1, new("time book changed", "", entries)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(scan + "&snapshot=" + first.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var latest = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scan + "&take=3"))!;
        Assert.NotEqual(first.SnapshotHash, latest.SnapshotHash);
        Assert.All(latest.Items.Where(item => item.BookId == book), item => Assert.Equal("no-match", item.Status));
        clock.Advance(TimeSpan.FromMinutes(2));
        using (var response = await owner.GetAsync(scan + "&snapshot=" + latest.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var rules = new TavernRegexScript("time-find", "time find", "{{isotime}}", "matched {{isodate}}", [], [5], PromptOnly: true, SubstituteRegex: 1);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/regex/{role:D}", new SaveTavernRegexSettings(0, true, [rules])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var global = (await owner.GetFromJsonAsync<TavernRegexSettings>($"/api/v1/tavern/regex/{Guid.Empty:D}"))!;
        var input = TimeZoneInfo.ConvertTime(clock.Now, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")).ToString("HH:mm", CultureInfo.InvariantCulture);
        clock.ResetReads();
        using (var response = await owner.PostAsJsonAsync("/api/v1/tavern/regex/test", new TestTavernRegex(chat, 1, global.Version, 1,
            input, new(5, IsPrompt: true), Time: new("America/New_York", "en"))))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<TavernRegexInspection>())!;
            Assert.Equal(1, clock.Reads); Assert.Equal(clock.Now, result.MacroTime!.Now);
            Assert.Equal("matched 2024-03-10", result.Result.Text); Assert.False(result.Persisted);
        }
        var current = (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!;
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(current.Version, prompts.Draft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed class TimeMacroClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UnixEpoch.UtcTicks;
        private long timestamp;
        private long reads;
        public DateTimeOffset Now => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public long Reads => Interlocked.Read(ref reads);
        public override DateTimeOffset GetUtcNow() { Interlocked.Increment(ref reads); return Now; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref timestamp);
        public void SetWall(DateTimeOffset value) => Interlocked.Exchange(ref ticks, value.UtcTicks);
        public void AdvanceWall(TimeSpan amount) => Interlocked.Add(ref ticks, amount.Ticks);
        public void Advance(TimeSpan amount) { AdvanceWall(amount); Interlocked.Add(ref timestamp, amount.Ticks); }
        public void ResetReads() => Interlocked.Exchange(ref reads, 0);
    }
}
