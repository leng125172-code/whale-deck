using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyWorldEntryOptions(HttpClient owner, HttpClient peer, PlatformDbContext db)
    {
        var token = CancellationToken.None;
        const string settingsPath = "/api/v1/tavern/worldbook-scan-settings";
        var original = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var bookPath = "/api/v1/tavern/worldbooks/" + book.ToString("D");
        var metadata = JsonSerializer.SerializeToElement(new
        {
            useProbability = true,
            probability = 100d,
            ignoreBudget = true,
            preventRecursion = true,
            excludeRecursion = true,
            delayUntilRecursion = false,
            group = "g, second",
            groupOverride = true,
            groupWeight = 0.125,
            useGroupScoring = (bool?)null,
            sticky = false,
            cooldown = 0,
            delay = (int?)null,
            outletName = "CaseSlot",
            position = 0,
            vendor = new { preserved = "opaque-metadata" }
        });
        var entry = new TavernWorldEntry(42, [], [], "参数条目", "选项 {{char}}", Constant: true, Position: 7, Source: metadata);
        var draft = new TavernWorldBookDraft("私有条目配置", "", [entry]);
        try
        {
            using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
                new SaveTavernCharacter(0, new("选项角色", "", "", "", "", [], "")))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(role, "配置上下文")))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await owner.PutAsJsonAsync(bookPath, new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 1, [book])))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await peer.GetAsync(bookPath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using (var response = await owner.PutAsJsonAsync(settingsPath, new SaveTavernWorldScanSettings(original.Version,
                original.Draft with { Recursive = true, MaximumSteps = 0, MinimumActivations = 0, BudgetPercent = 100, BudgetCap = 1, UseGroupScoring = true })))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var repository = new TavernConversationRepository(db);
            var source = (await repository.ReadContextAsync("tavern-http-source-order", chat, 1, token))!;
            var auditCount = await db.AuditEvents.CountAsync(token);
            using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
            var tokenizer = new TavernTextTokenizer();
            TavernWorldActivationResult Evaluate(TavernContextSource input) => TavernWorldActivation.EvaluateConfigured(input, null, 10000,
                TavernTokenizer.Cl100kBase, runtime, tokenizer, token, random: () => 0.5);
            var activated = Evaluate(source); Assert.Equal(1, activated.TokenBudget);
            var selected = Assert.Single(activated.Selected); Assert.Equal("选项 选项角色", selected.Content);
            Assert.True(tokenizer.Count(selected.Content, TavernTokenizer.Cl100kBase) > activated.TokenBudget);
            var plan = TavernWorldPlacement.Build(activated, (item, _) => item.Content, token);
            Assert.Equal(selected.Content, TavernWorldPlacement.ExpandOutlets("{{OUTLET::CaseSlot}}", plan, token));
            Assert.Empty(TavernWorldPlacement.ExpandOutlets("{{outlet::caseslot}}", plan, token));
            Assert.Equal(auditCount, await db.AuditEvents.CountAsync(token));
            Assert.Equal("选项 {{char}}", Assert.Single(source.WorldBooks!.Books).Draft.Entries![0].Content);
            var changed = JsonNode.Parse(metadata.GetRawText())!.AsObject(); changed["probability"] = 37.125;
            draft = draft with { Entries = [entry with { Source = JsonSerializer.SerializeToElement(changed) }] };
            using (var response = await owner.PutAsJsonAsync(bookPath, new SaveTavernWorldBook(1, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var later = (await repository.ReadContextAsync("tavern-http-source-order", chat, 1, token))!;
            Assert.Empty(Evaluate(later).Selected); Assert.Single(Evaluate(source).Selected);
            using (var response = await owner.GetAsync(bookPath + "/export?expectedVersion=2"))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
                using var exported = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
                var item = exported.RootElement.GetProperty("entries").GetProperty("42");
                Assert.Equal(37.125, item.GetProperty("probability").GetDouble()); Assert.Equal(0.125, item.GetProperty("groupWeight").GetDouble());
                Assert.Equal(7, item.GetProperty("position").GetInt32()); Assert.Equal("CaseSlot", item.GetProperty("outletName").GetString());
                Assert.False(item.GetProperty("delayUntilRecursion").GetBoolean()); Assert.False(item.GetProperty("sticky").GetBoolean());
                Assert.Equal(JsonValueKind.Null, item.GetProperty("useGroupScoring").ValueKind);
                Assert.Equal("opaque-metadata", item.GetProperty("vendor").GetProperty("preserved").GetString());
            }
            changed["sticky"] = 3;
            using (var response = await owner.PutAsJsonAsync(bookPath, new SaveTavernWorldBook(2,
                draft with { Entries = [entry with { Source = JsonSerializer.SerializeToElement(changed) }] }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var timed = (await repository.ReadContextAsync("tavern-http-source-order", chat, 1, token))!;
            Assert.Equal("TAVERN_WORLD_TIMED_SNAPSHOT_REQUIRED", Assert.Throws<InvalidOperationException>(() => Evaluate(timed)).Message);
        }
        finally
        {
            var current = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
            using var response = await owner.PutAsJsonAsync(settingsPath, new SaveTavernWorldScanSettings(current.Version, original.Draft));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
