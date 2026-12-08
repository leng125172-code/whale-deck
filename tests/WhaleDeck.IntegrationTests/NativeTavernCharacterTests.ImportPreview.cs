using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private sealed class ImportPreviewClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Offset;
    }

    private static async Task VerifyImportPreview(HttpClient owner, HttpClient secondOwnerSession, HttpClient peer,
        CardLinkFixture source, Directory directory, ImportPreviewClock clock)
    {
        const string known = "未分配"; // Existing layout label verified earlier in this same user library.
        const string fresh = "preview-new";
        static string PreviewPath(string role, TavernCardImportPreview preview) => role + "/card-preview/" + preview.PreviewId.ToString("D");
        string[] embedded = [known, fresh, "  PREVIEW-NEW  ", ""];
        var json = new
        {
            name = "Preview card", description = "Portable role body", personality = "", scenario = "",
            first_mes = "", mes_example = "", tags = embedded
        };
        async Task<TavernCardImportPreview> StageJson(string role, long expectedVersion)
        {
            using var response = await owner.PutAsJsonAsync(role + $"/card?expectedVersion={expectedVersion}&preview=true", json);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return Assert.IsType<TavernCardImportPreview>(await response.Content.ReadFromJsonAsync<TavernCardImportPreview>());
        }

        var path = PathFor(Guid.NewGuid());
        var preview = await StageJson(path, 0);
        var confirm = PreviewPath(path, preview);
        Assert.False(preview.ReplacesExisting);
        Assert.Equal("Preview card", preview.Name);
        Assert.Equal([new TavernPreviewTag(known, true), new(fresh, false)], preview.Tags);
        using (var unreadable = await owner.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, unreadable.StatusCode);
        using (var elsewhere = await owner.PutAsJsonAsync(PreviewPath(PathFor(Guid.NewGuid()), preview),
            new ConfirmTavernCardImport([known])))
            Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        using (var elsewhere = await peer.PutAsJsonAsync(confirm, new ConfirmTavernCardImport([known])))
            Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        using (var anotherSession = await secondOwnerSession.PutAsJsonAsync(confirm, new ConfirmTavernCardImport([known])))
            Assert.Equal(HttpStatusCode.NotFound, anotherSession.StatusCode);
        using (var invented = await owner.PutAsJsonAsync(confirm, new ConfirmTavernCardImport(["not in the card"])))
            Assert.Equal(HttpStatusCode.BadRequest, invented.StatusCode);
        using (var saved = await owner.PutAsJsonAsync(confirm, new ConfirmTavernCardImport([known])))
        {
            Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
            var card = (await saved.Content.ReadFromJsonAsync<TavernCharacter>())!;
            Assert.Equal(known, Assert.Single(card.Organization.Tags));
            Assert.Equal(embedded, card.Draft.Metadata!.EmbeddedTags);
        }
        using (var replay = await owner.PutAsJsonAsync(confirm, new ConfirmTavernCardImport([known])))
            Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);

        var stale = await StageJson(path, 1);
        Assert.True(stale.ReplacesExisting);
        using (var change = await owner.PutAsJsonAsync(path + "/organization",
            new SaveTavernCharacterOrganization(1, true, [known, "existing-library"])))
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        using (var staleConfirm = await owner.PutAsJsonAsync(PreviewPath(path, stale), new ConfirmTavernCardImport([fresh])))
            Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        Assert.Equal(2L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);

        var replacement = await StageJson(path, 2);
        using (var replaced = await owner.PutAsJsonAsync(PreviewPath(path, replacement), new ConfirmTavernCardImport([fresh])))
        {
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
            var card = (await replaced.Content.ReadFromJsonAsync<TavernCharacter>())!;
            Assert.True(card.Organization.Favorite);
            Assert.Equal([known, "existing-library", fresh], card.Organization.Tags);
            Assert.Equal(embedded, card.Draft.Metadata!.EmbeddedTags);
        }

        var cancelled = await StageJson(path, 3);
        using (var discarded = await owner.DeleteAsync(PreviewPath(path, cancelled)))
            Assert.Equal(HttpStatusCode.NoContent, discarded.StatusCode);
        using (var afterCancel = await owner.PutAsJsonAsync(PreviewPath(path, cancelled), new ConfirmTavernCardImport([])))
            Assert.Equal(HttpStatusCode.NotFound, afterCancel.StatusCode);

        source.Payload = JsonSerializer.SerializeToUtf8Bytes(json);
        var linkRole = PathFor(Guid.NewGuid());
        var reads = source.Reads;
        using (var stagedLink = await owner.PutAsJsonAsync(linkRole + "/card-link?expectedVersion=0&preview=true",
            new ImportTavernCharacterLink("https://raw.githubusercontent.com/example/cards/main/role.json")))
        {
            Assert.Equal(HttpStatusCode.Accepted, stagedLink.StatusCode);
            var fromLink = (await stagedLink.Content.ReadFromJsonAsync<TavernCardImportPreview>())!;
            using var linkConfirmed = await owner.PutAsJsonAsync(PreviewPath(linkRole, fromLink), new ConfirmTavernCardImport([fresh, known]));
            Assert.Equal(HttpStatusCode.Created, linkConfirmed.StatusCode);
            Assert.Equal(reads + 1, source.Reads);
            Assert.Equal([known, fresh], (await linkConfirmed.Content.ReadFromJsonAsync<TavernCharacter>())!.Organization.Tags);
        }

        var pngRole = PathFor(Guid.NewGuid());
        using (var apng = PngContent(AnimatedCardFixture()))
        using (var stagedPng = await owner.PutAsync(pngRole + "/card.png?expectedVersion=0&preview=true", apng))
        {
            Assert.Equal(HttpStatusCode.Accepted, stagedPng.StatusCode);
            var fromPng = (await stagedPng.Content.ReadFromJsonAsync<TavernCardImportPreview>())!;
            Assert.Empty(fromPng.Tags);
            using var pngConfirmed = await owner.PutAsJsonAsync(PreviewPath(pngRole, fromPng), new ConfirmTavernCardImport([]));
            Assert.Equal(HttpStatusCode.Created, pngConfirmed.StatusCode);
            Assert.Contains(PngChunks(await owner.GetByteArrayAsync(pngRole + "/avatar.png")), chunk => chunk.Type == "fdAT");
        }

        var archiveRole = PathFor(Guid.NewGuid());
        using (var archive = new ByteArrayContent(CreateCharx(PackCard, (CoverPath, InterlacedCardFixture()), (NotesPath, EditorNotes))))
        {
            archive.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var stagedArchive = await owner.PutAsync(archiveRole + "/card.charx?expectedVersion=0&preview=true", archive);
            Assert.Equal(HttpStatusCode.Accepted, stagedArchive.StatusCode);
            var fromArchive = (await stagedArchive.Content.ReadFromJsonAsync<TavernCardImportPreview>())!;
            using var archiveConfirmed = await owner.PutAsJsonAsync(PreviewPath(archiveRole, fromArchive), new ConfirmTavernCardImport([]));
            Assert.Equal(HttpStatusCode.Created, archiveConfirmed.StatusCode);
            Assert.Equal(EditorNotes, ReadCharx(await owner.GetByteArrayAsync(archiveRole + "/card.charx"))[NotesPath]);
        }

        var expireRole = PathFor(Guid.NewGuid());
        var expiring = await StageJson(expireRole, 0);
        directory.RevokedSubject = "tavern-http-owner";
        using (var revoked = await owner.PutAsJsonAsync(PreviewPath(expireRole, expiring), new ConfirmTavernCardImport([fresh])))
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        directory.RevokedSubject = null;
        clock.Offset = TimeSpan.FromMinutes(11);
        using (var expired = await owner.PutAsJsonAsync(PreviewPath(expireRole, expiring), new ConfirmTavernCardImport([fresh])))
            Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        using (var unreadable = await owner.GetAsync(expireRole))
            Assert.Equal(HttpStatusCode.NotFound, unreadable.StatusCode);
    }
}
