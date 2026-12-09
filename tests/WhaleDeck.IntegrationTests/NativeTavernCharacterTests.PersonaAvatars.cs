using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonaAvatars(HttpClient owner, HttpClient editor, HttpClient anonymous,
        HttpClient denied, Directory directory)
    {
        const string endpoint = "/api/v1/tavern/personas";
        var first = new TavernPersona(Guid.NewGuid(), "头像角色", "保留的管理标题", "保留的描述", "history", 2, "assistant");
        var last = first with { Id = Guid.NewGuid(), Name = "另一个角色" };
        var initial = (await editor.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        var draft = new TavernPersonaDraft([first, last], first.Id, last.Id);
        using (var response = await editor.PutAsJsonAsync(endpoint, new SaveTavernPersonas(initial.Version, draft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var version = initial.Version + 1;
        var path = endpoint + $"/{first.Id:D}/avatar.png";
        using (var response = await anonymous.GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await editor.GetAsync(path)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var request = new HttpRequestMessage(HttpMethod.Put, path + "?expectedVersion=" + version)
        { Content = PngContent(AnimatedCardFixture()) })
        {
            request.Headers.Add("Origin", "http://outside.example");
            using var response = await editor.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var content = new StringContent("not a PNG"))
        using (var response = await editor.PutAsync(path + "?expectedVersion=" + version, content))
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        using (var content = PngContent(AnimatedCardFixture(shortFrame: true)))
        using (var response = await editor.PutAsync(path + "?expectedVersion=" + version, content))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("TAVERN_PERSONA_AVATAR_INVALID", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        using (var oversized = new HttpRequestMessage(HttpMethod.Put, path + "?expectedVersion=" + version)
        { Content = PngContent(new byte[TavernPngCard.MaximumImageBytes + 1]) })
        {
            oversized.Headers.ExpectContinue = true;
            using var response = await editor.SendAsync(oversized);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        Assert.Equal(version, (await editor.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        using (var content = PngContent(AnimatedCardFixture()))
        using (var response = await editor.PutAsync(path + "?expectedVersion=" + version, content))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!;
            Assert.Equal(++version, result.Version);
            Assert.Equal(JsonSerializer.Serialize(TavernPersonaBindings.Normalize(draft)), JsonSerializer.Serialize(result.Draft));
            Assert.Equal([first.Id], result.AvatarIds!);
        }
        var animated = await editor.GetByteArrayAsync(path);
        var chunks = PngChunks(animated);
        Assert.Equal(["IHDR", "acTL", "fcTL", "IDAT", "fcTL", "fdAT", "IEND"], chunks.Select(chunk => chunk.Type));
        using (var response = await editor.GetAsync(path))
        {
            Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
            Assert.True(response.Headers.CacheControl!.NoStore);
        }
        var still = PngChunks(await editor.GetByteArrayAsync(path + "?still=true"));
        Assert.Equal(["IHDR", "IDAT", "IEND"], still.Select(chunk => chunk.Type));
        // Both owners may choose the same opaque ID; it never makes the image shared.
        var owned = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(owned.Version,
            owned.Draft with { Personas = [.. owned.Draft.Personas!, first] })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        owned = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var content = PngContent(InterlacedCardFixture()))
        using (var response = await owner.PutAsync(path + "?expectedVersion=" + owned.Version, content))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(animated, await owner.GetByteArrayAsync(path));
        Assert.Equal(animated, await editor.GetByteArrayAsync(path));
        using (var response = await editor.DeleteAsync(path + "?expectedVersion=" + (version - 1)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        // A metadata edit and image replacement share the same compare-and-swap transaction.
        var edited = draft with { Personas = [first with { Title = "新管理标题" }, last] };
        using var replacement = PngContent(InterlacedCardFixture());
        var competing = await Task.WhenAll(editor.PutAsJsonAsync(endpoint, new SaveTavernPersonas(version, edited)),
            editor.PutAsync(path + "?expectedVersion=" + version, replacement));
        try
        {
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict);
            var result = (await editor.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
            Assert.Equal(++version, result.Version);
            var picture = await editor.GetByteArrayAsync(path);
            if (competing[0].StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal("新管理标题", result.Draft.Personas![0].Title);
                Assert.Equal(animated, picture);
            }
            else
            {
                Assert.Equal("保留的管理标题", result.Draft.Personas![0].Title);
                Assert.DoesNotContain(PngChunks(picture), chunk => chunk.Type == "acTL");
            }
        }
        finally { foreach (var response in competing) response.Dispose(); }
        using (var response = await editor.DeleteAsync(path + "?expectedVersion=" + version))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(++version, (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!.Version);
        }
        using (var response = await editor.GetAsync(path)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var content = PngContent(AnimatedCardFixture()))
        using (var response = await editor.PutAsync(path + "?expectedVersion=" + version, content))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            version++;
        }
        directory.RevokedSubject = "tavern-http-other";
        using (var response = await editor.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await editor.DeleteAsync(path + "?expectedVersion=" + version)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        directory.RevokedSubject = null;
        using (var response = await editor.PutAsJsonAsync(endpoint, new SaveTavernPersonas(version, new([last], null, last.Id))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await editor.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty((await editor.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.AvatarIds!);
        Assert.NotEmpty(await owner.GetByteArrayAsync(path));
    }
}
