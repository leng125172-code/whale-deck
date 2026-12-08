using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyLibraryLayout(HttpClient owner, HttpClient other)
    {
        const string endpoint = "/api/v1/tavern/characters";
        const string layoutPath = endpoint + "/library/layout";
        const string backupPath = endpoint + "/library/backup";
        const string restorePath = endpoint + "/library/restore";
        const string closedTag = "Archive%_";
        const string openTag = "Featured";
        async Task<Guid> Create(string name, bool favorite, params string[] tags)
        {
            var id = Guid.NewGuid();
            using var created = await owner.PutAsJsonAsync(PathFor(id),
                new SaveTavernCharacter(0, new(name, "backup excludes this private description", null, null, null, [], null)));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            if (!favorite && tags.Length == 0) return id;
            using var tagged = await owner.PutAsJsonAsync(PathFor(id) + "/organization",
                new SaveTavernCharacterOrganization(1, favorite, tags));
            Assert.Equal(HttpStatusCode.OK, tagged.StatusCode);
            return id;
        }

        var closed = await Create("Layout A", true, closedTag);
        var shared = await Create("Layout B", false, closedTag, openTag);
        var open = await Create("Layout C", false, openTag, "ArchiveXX");
        var plain = await Create("Layout D", false);
        var otherRole = Assert.Single((await other.GetFromJsonAsync<TavernCharacterPage>(
            endpoint + "?search=Library%20Warm"))!.Items);
        using (var deniedBackup = await other.GetAsync(backupPath))
            Assert.Equal(HttpStatusCode.Forbidden, deniedBackup.StatusCode);

        var layout = new TavernLibraryLayout(0, true, [
            new(closedTag, "#135abc", "#ffffff", "closed"),
            new(openTag, null, null, "open"),
            new("未分配", null, null, "none")
        ]);
        using (var malformed = await owner.PutAsJsonAsync(layoutPath, layout with
        {
            Tags = [new(closedTag, "rgba(0,0,0,0)", null, "closed")]
        }))
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        using (var duplicate = await owner.PutAsJsonAsync(layoutPath, layout with
        {
            Tags = [new(closedTag, null, null, "none"), new(closedTag.ToLowerInvariant(), null, null, "open")]
        }))
            Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        using (var saved = await owner.PutAsJsonAsync(layoutPath, layout))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            layout = (await saved.Content.ReadFromJsonAsync<TavernLibraryLayout>())!;
            Assert.Equal(1L, layout.Version);
            Assert.Equal("#135ABC", layout.Tags[0].Background);
            Assert.Equal("#FFFFFF", layout.Tags[0].TextColor);
        }
        Assert.Empty((await other.GetFromJsonAsync<TavernLibraryLayout>(layoutPath))!.Tags);
        Assert.Equal("未分配", Assert.Single((await owner.GetFromJsonAsync<string[]>(endpoint + "/tags?search=未分配"))!));
        using (var stale = await owner.PutAsJsonAsync(layoutPath, layout with { Version = 0 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        async Task<Guid[]> Listed(string conditions) =>
            (await owner.GetFromJsonAsync<TavernCharacterPage>(endpoint + "?search=Layout" + conditions))!.Items
                .Select(row => row.Id).ToArray();
        Assert.Equal([open, plain], await Listed(""));
        Assert.Equal([plain], await Listed("&offset=1&take=1"));
        Assert.Equal([shared, open], await Listed("&folder=featured"));
        var encodedClosed = Uri.EscapeDataString(closedTag);
        Assert.Equal([closed, shared], await Listed("&folder=" + encodedClosed));
        Assert.Equal([closed, shared], await Listed("&includeTags=" + encodedClosed));
        using (var invalidFolder = await owner.GetAsync(endpoint + "?folder=does-not-exist"))
            Assert.Equal(HttpStatusCode.NotFound, invalidFolder.StatusCode);

        using var backupResponse = await owner.GetAsync(backupPath);
        Assert.Equal(HttpStatusCode.OK, backupResponse.StatusCode);
        Assert.Contains("whaledeck-character-library.json", backupResponse.Content.Headers.ContentDisposition!.ToString(),
            StringComparison.Ordinal);
        var backup = (await backupResponse.Content.ReadFromJsonAsync<TavernLibraryBackup>())!;
        Assert.DoesNotContain("backup excludes this private description", await backupResponse.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(backup.Characters, row => row.Id == otherRole.Id);
        Assert.Equal(layout.Tags, backup.Tags);
        Assert.Empty(Assert.Single(backup.Characters, row => row.Id == plain).Tags);

        using (var changed = await owner.PutAsJsonAsync(PathFor(plain) + "/organization",
            new SaveTavernCharacterOrganization(1, true, ["temporary"])))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using (var renamed = await owner.PostAsJsonAsync(endpoint + "/tags/change",
            new ChangeTavernLibraryTag(closedTag, "Retired", null)))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            var changedLayout = (await renamed.Content.ReadFromJsonAsync<TavernLibraryTagResult>())!.Layout;
            Assert.Equal("Retired", changedLayout.Tags[0].Name);
            Assert.Equal("#135ABC", changedLayout.Tags[0].Background);
        }
        using (var staleRestore = await owner.PostAsJsonAsync(restorePath, new RestoreTavernLibrary(1, backup, null)))
            Assert.Equal(HttpStatusCode.Conflict, staleRestore.StatusCode);
        var externalAssignment = new TavernLibraryAssignment(otherRole.Id, true, ["foreign"]);
        var submitted = backup with { Characters = [.. backup.Characters, externalAssignment, new(Guid.NewGuid(), false, [])] };
        using (var corrupt = await owner.PostAsJsonAsync(restorePath, new RestoreTavernLibrary(2,
            submitted with { Characters = [.. submitted.Characters, externalAssignment] }, null)))
            Assert.Equal(HttpStatusCode.BadRequest, corrupt.StatusCode);
        using (var incomplete = await owner.PostAsJsonAsync(restorePath, new
        {
            ExpectedVersion = 2, Backup = new
            {
                backup.FormatVersion, backup.FoldersEnabled, backup.Tags,
                Characters = new[] { new { Id = plain, Tags = Array.Empty<string>() } }
            }
        }))
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        using var restored = await owner.PostAsJsonAsync(restorePath, new RestoreTavernLibrary(2, submitted, new(plain, 2)));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var result = (await restored.Content.ReadFromJsonAsync<TavernLibraryRestoreResult>())!;
        Assert.Equal(3, result.Updated);
        Assert.Equal(2, result.Skipped);
        Assert.Equal(3L, result.Layout.Version);
        Assert.Equal(plain, result.UpdatedCharacter!.Id);
        Assert.False(result.UpdatedCharacter.Organization.Favorite);
        Assert.Equal("COZY", Assert.Single((await other.GetFromJsonAsync<TavernCharacter>(PathFor(otherRole.Id)))!.Organization.Tags));
        Assert.Equal([closed, shared], await Listed("&folder=" + encodedClosed));
    }
}
