using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyWorldSourceOrder(HttpClient owner)
    {
        const string booksPath = "/api/v1/tavern/worldbooks";
        const string settingsPath = "/api/v1/tavern/worldbook-scan-settings";
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var persona = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("ordering role", "", "", "", "", [], "")))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(role, "ordering chat")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/personas", new SaveTavernPersonas(0,
            new([new(persona, "ordering identity", "", "", "prompt", 0, "system")], persona, persona))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scanPath = $"/api/v1/ai/conversations/{chat:D}/worldbook-scan?expectedVersion=1&personaId={persona:D}&personaSettingsVersion=1";
        var originalSettings = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
        var originals = new List<TavernWorldBookBinding>();
        foreach (var (scope, id) in new[] { ("global", Guid.Empty), ("character", role), ("chat", chat), ("persona", persona) })
            originals.Add((await owner.GetFromJsonAsync<TavernWorldBookBinding>($"{booksPath}/bindings/{scope}/{id:D}"))!);
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var created = new List<Guid>();
        var orders = new[] { 900, 700, 1, 500, 0 };
        try
        {
            for (var index = 0; index < ids.Length; index++)
            {
                var draft = new TavernWorldBookDraft("source-order-" + index, "", [
                    new(1, [], [], "second", "ORDER_BODY_MUST_NOT_LEAK", Constant: true, Order: orders[index]),
                    new(0, [], [], "first", "ORDER_BODY_MUST_NOT_LEAK", Constant: true, Order: orders[index])]);
                using var response = await owner.PutAsJsonAsync($"{booksPath}/{ids[index]:D}", new SaveTavernWorldBook(0, draft));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode); created.Add(ids[index]);
            }
            await Bind(originals[0], [ids[0], ids[3]]);
            await Bind(originals[1], [ids[1], ids[3]], ids[1]);
            await Bind(originals[2], [ids[2]]);
            await Bind(originals[3], [ids[4]]);
            TavernWorldKeywordScanResult? previous = null;
            foreach (var (strategy, expected) in new[] {
                ("character-first", new[] { 2, 4, 1, 0, 3 }),
                ("global-first", new[] { 2, 4, 0, 3, 1 }),
                ("evenly", new[] { 2, 4, 0, 1, 3 }) })
            {
                var current = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
                using (var response = await owner.PutAsJsonAsync(settingsPath, new SaveTavernWorldScanSettings(current.Version,
                    current.Draft with { InsertionStrategy = strategy }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                if (previous is not null)
                    using (var response = await owner.GetAsync(scanPath + "&offset=3&snapshot=" + previous.SnapshotHash))
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var first = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&take=3"))!;
                var second = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&offset=3&take=100&snapshot=" + first.SnapshotHash))!;
                var rows = first.Items.Concat(second.Items).ToArray();
                Assert.Equal(strategy, first.Settings.InsertionStrategy);
                Assert.Equal(expected.SelectMany(index => new[] { ids[index], ids[index] }), rows.Select(item => item.BookId));
                Assert.Equal(10, first.Entries); Assert.Equal(10, rows.Length);
                Assert.All(rows.Chunk(2), chunk => Assert.Equal([0, 1], chunk.Select(item => item.Uid)));
                Assert.All(rows.Where(item => item.BookId == ids[3]), item => Assert.Equal("global", item.SourceScope));
                Assert.All(rows.Where(item => item.BookId == ids[4]), item => Assert.Equal("persona", item.SourceScope));
                Assert.False(first.ActivationEvaluated); Assert.False(first.PromptApplied);
                using (var response = await owner.GetAsync(scanPath))
                    Assert.DoesNotContain("ORDER_BODY_MUST_NOT_LEAK", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
                previous = first;
            }
            var saved = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
            foreach (var invalid in new[] { "future-strategy", "", null })
                using (var response = await owner.PutAsJsonAsync(settingsPath, new SaveTavernWorldScanSettings(saved.Version,
                    saved.Draft with { InsertionStrategy = invalid! }))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(saved, await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath));
        }
        finally
        {
            foreach (var original in originals) await Bind(original, original.BookIds, original.PrimaryBookId);
            var current = (await owner.GetFromJsonAsync<TavernWorldScanSettings>(settingsPath))!;
            using (var response = await owner.PutAsJsonAsync(settingsPath, new SaveTavernWorldScanSettings(current.Version, originalSettings.Draft)))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            foreach (var id in created)
                using (var response = await owner.DeleteAsync($"{booksPath}/{id:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        async Task Bind(TavernWorldBookBinding original, Guid[] books, Guid? primary = null)
        {
            var path = $"{booksPath}/bindings/{original.Scope}/{original.TargetId:D}";
            var current = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(path))!;
            using var response = await owner.PutAsJsonAsync(path, new SaveTavernWorldBookBinding(current.Version, current.TargetVersion, books, primary));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
