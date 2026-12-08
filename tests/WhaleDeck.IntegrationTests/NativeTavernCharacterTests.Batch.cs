using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyBatchTagOperations(HttpClient owner)
    {
        const string endpoint = "/api/v1/tavern/characters";
        const string batch = endpoint + "/organization";
        const string common = "Shared%_";
        async Task<Guid> Seed(string name, string[] portableTags, string[] libraryTags)
        {
            var id = Guid.NewGuid();
            using var imported = await owner.PutAsJsonAsync($"{PathFor(id)}/card?expectedVersion=0", new
            {
                name, description = "Preserved role body", personality = "", scenario = "", first_mes = "",
                mes_example = "", tags = portableTags
            });
            Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
            using var organized = await owner.PutAsJsonAsync(PathFor(id) + "/organization",
                new SaveTavernCharacterOrganization(1, false, libraryTags));
            Assert.Equal(HttpStatusCode.OK, organized.StatusCode);
            return id;
        }

        var left = await Seed("Batch One",
            ["  New A  ", "new a", "archive%_", "未分配", "COZY", "", new string('x', 81)], [common, "Keep A"]);
        var right = await Seed("Batch Two", ["New B", "keep a", "bad\u0001tag"], ["shared%_", "Keep B"]);
        var originalCard = await owner.GetByteArrayAsync(PathFor(left) + "/card");
        var versions = new[] { new TavernCharacterReference(left, 2), new TavernCharacterReference(right, 2) };
        async Task<TavernCharacterSummary[]> Apply(string mode, bool? favorite = null)
        {
            using var response = await owner.PostAsJsonAsync(batch,
                new OrganizeTavernCharacters(versions, favorite, null, null, mode));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var saved = (await response.Content.ReadFromJsonAsync<TavernCharacterSummary[]>())!;
            Assert.Equal(2, saved.Length);
            versions = saved.Select(row => new TavernCharacterReference(row.Id, row.Version)).ToArray();
            return saved;
        }

        using (var mixed = await owner.PostAsJsonAsync(batch,
            new OrganizeTavernCharacters(versions, null, ["invalid"], null, "clear-all")))
            Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        using (var unknown = await owner.PostAsJsonAsync(batch, new OrganizeTavernCharacters(versions, null, null, null, "invalid")))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using (var stale = await owner.PostAsJsonAsync(batch,
            new OrganizeTavernCharacters([versions[0], new(right, 1)], null, null, null, "clear-all")))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var clearedShared = await Apply("clear-shared");
        Assert.Equal("Keep A", Assert.Single(Assert.Single(clearedShared, row => row.Id == left).Organization.Tags));
        Assert.Equal("Keep B", Assert.Single(Assert.Single(clearedShared, row => row.Id == right).Organization.Tags));
        var adoptedExisting = await Apply("adopt-existing");
        Assert.Equal(["Keep A", "Archive%_", "未分配"], Assert.Single(adoptedExisting, row => row.Id == left).Organization.Tags);
        Assert.Equal(["Keep B", "Keep A"], Assert.Single(adoptedExisting, row => row.Id == right).Organization.Tags);

        var adoptedAll = await Apply("adopt-all", true);
        Assert.All(adoptedAll, row => Assert.True(row.Organization.Favorite));
        Assert.Equal(["Keep A", "Archive%_", "未分配", "New A", "COZY"],
            Assert.Single(adoptedAll, row => row.Id == left).Organization.Tags);
        Assert.Equal(["Keep B", "Keep A", "New B"], Assert.Single(adoptedAll, row => row.Id == right).Organization.Tags);
        var repeated = await Apply("adopt-all", true);
        Assert.Equal(adoptedAll.OrderBy(row => row.Id).Select(row => row.Version),
            repeated.OrderBy(row => row.Id).Select(row => row.Version));
        Assert.Equal(originalCard, await owner.GetByteArrayAsync(PathFor(left) + "/card"));

        var clearedAll = await Apply("clear-all");
        Assert.All(clearedAll, row =>
        {
            Assert.True(row.Organization.Favorite);
            Assert.Empty(row.Organization.Tags);
        });
        var leftVersion = Assert.Single(clearedAll, row => row.Id == left).Version;
        using (var filled = await owner.PutAsJsonAsync(PathFor(left) + "/organization",
            new SaveTavernCharacterOrganization(leftVersion, true,
                Enumerable.Range(1, 64).Select(index => $"full-{index}").ToArray())))
            Assert.Equal(HttpStatusCode.OK, filled.StatusCode);
        var rightVersion = Assert.Single(clearedAll, row => row.Id == right).Version;
        using (var overflow = await owner.PostAsJsonAsync(batch,
            new OrganizeTavernCharacters([new(left, leftVersion + 1), new(right, rightVersion)], false, null, null, "adopt-all")))
            Assert.Equal(HttpStatusCode.BadRequest, overflow.StatusCode);
        var unmodified = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(right)))!;
        Assert.Equal(rightVersion, unmodified.Version);
        Assert.True(unmodified.Organization.Favorite);
        Assert.Empty(unmodified.Organization.Tags);
        Assert.Equal(originalCard, await owner.GetByteArrayAsync(PathFor(left) + "/card"));
    }
}
