using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyWorldActivationSettings(HttpClient owner, HttpClient peer, HttpClient anonymous, HttpClient denied,
        PlatformDbContext db)
    {
        const string path = "/api/v1/tavern/worldbook-scan-settings";
        var original = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(path))!;
        var peerOriginal = (await peer.GetFromJsonAsync<TavernWorldScanSettings>(path))!;
        var draft = original.Draft with
        {
            Recursive = true,
            MaximumSteps = 4,
            MinimumActivations = 0,
            MinimumDepthMaximum = 7,
            BudgetPercent = 12.5,
            BudgetCap = 31,
            UseGroupScoring = true,
            NotifyOnOverflow = true
        };
        async Task<TavernWorldScanSettings> Read() => (await owner.GetFromJsonAsync<TavernWorldScanSettings>(path))!;
        try
        {
            using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(original.Version, draft)))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var saved = await Read(); Assert.Equal(draft, saved.Draft); Assert.Equal(original.Version + 1, saved.Version);
            Assert.Equal(peerOriginal, await peer.GetFromJsonAsync<TavernWorldScanSettings>(path));
            using (var response = await owner.GetAsync(path)) Assert.True(response.Headers.CacheControl!.NoStore);
            TavernWorldScanDraft[] invalid = [draft with { MaximumSteps = 1001 }, draft with { MinimumActivations = 1 },
                draft with { MaximumSteps = 0, MinimumActivations = 8193 }, draft with { MinimumDepthMaximum = -1 },
                draft with { BudgetPercent = 100.1 }, draft with { BudgetCap = -1 }];
            foreach (var value in invalid)
                using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(saved.Version, value)))
                    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using (var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(original.Version, original.Draft)))
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single();
            owner.DefaultRequestHeaders.Remove(CsrfHeader);
            try
            {
                using var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(saved.Version, draft));
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
            finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
            using (var response = await anonymous.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(saved.Version, draft)))
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); // Missing Origin is refused before authentication.
                Assert.Equal("ORIGIN_MISMATCH", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
            using (var request = new HttpRequestMessage(HttpMethod.Put, path)
            { Content = JsonContent.Create(new SaveTavernWorldScanSettings(saved.Version, draft)) })
            {
                request.Headers.Add("Origin", owner.BaseAddress!.GetLeftPart(UriPartial.Authority));
                using var response = await anonymous.SendAsync(request);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            var deniedCsrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
            using (var request = new HttpRequestMessage(HttpMethod.Put, path)
            { Content = JsonContent.Create(new SaveTavernWorldScanSettings(saved.Version, draft)) })
            {
                request.Headers.Add("Origin", owner.BaseAddress!.GetLeftPart(UriPartial.Authority));
                request.Headers.Add(CsrfHeader, deniedCsrf.Token);
                using var response = await denied.SendAsync(request);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("AUTH_FORBIDDEN", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
            Assert.Equal(saved, await Read());
            var actor = Actor("tavern-http-source-order") with { TraceId = "world-activation-settings-commit-denied" };
            static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernWorldScanSettingsRepository(db).SaveAsync(actor,
                new(saved.Version, draft with { BudgetCap = 1 }), DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
            Assert.Equal(saved, await Read()); Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
            var competing = await Task.WhenAll(owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(saved.Version, draft with { BudgetCap = 32 })),
                owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(saved.Version, draft with { BudgetCap = 33 })));
            try { Assert.Single(competing, item => item.StatusCode == HttpStatusCode.OK); Assert.Single(competing, item => item.StatusCode == HttpStatusCode.Conflict); }
            finally { foreach (var item in competing) item.Dispose(); }
            var current = await Read(); Assert.Equal(saved.Version + 1, current.Version); Assert.True(current.Draft.BudgetCap is 32 or 33);
            var events = await db.AuditEvents.Where(row => row.ActorSubject == actor.Subject && row.Action == "tavern.worldbook.scan-settings").ToArrayAsync();
            Assert.All(events, item => Assert.Null(item.DetailJson));
        }
        finally
        {
            var current = await Read();
            using var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldScanSettings(current.Version, original.Draft));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
