using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteDraftTlsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Certificate = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly SiteListener Http = new("127.0.0.1", 18080), Https = new("::1", 18443);
    private static readonly StaticSiteDefinition Routing = new(Site, [Http, Https], ["one.example"]);
    private static readonly TerminalActor Actor = new("owner", null, [], new string('a', 64), "tls-draft", null);

    [Fact]
    public void HttpRequestAndResponseKeepTheirExactOriginalJsonShape()
    {
        var key = Guid.NewGuid();
        var write = WebsiteDraftWrite.Create(Actor, key, "Create", 0, "website", "sites", Routing);
        var old = JsonSerializer.Serialize(new { ActorSubject = Actor.Subject, Actor.LoginBinding, IdempotencyKey = key,
            Action = "Create", ExpectedVersion = 0L, DisplayName = "website", ContentRootId = "sites", write.Routing }, Json);
        Assert.Equal(WebsiteDraftWrite.Hash(old), write.RequestSha256);
        var now = DateTimeOffset.UtcNow;
        var snapshot = new WebsiteDraftSnapshot(Site, "website", "sites", write.Routing, 1, 1, "Draft", now, now);
        var oldResponse = JsonSerializer.Serialize(new { snapshot.SiteId, snapshot.DisplayName, snapshot.ContentRootId, snapshot.Routing,
            snapshot.Version, snapshot.CatalogRevision, snapshot.State, snapshot.CreatedAtUtc, snapshot.UpdatedAtUtc }, Json);
        Assert.Equal(oldResponse, WebsiteDraftWrite.SerializeSnapshot(snapshot));
        Assert.Null(WebsiteDraftWrite.ReadSnapshot(oldResponse, WebsiteDraftWrite.Hash(oldResponse)).Tls);
    }

    [Fact]
    public void TlsSelectionsAreCanonicalFrozenAndIncludedInTheRequestHash()
    {
        var listeners = new[] { new SiteListener("0:0:0:0:0:0:0:1", 18443) };
        var key = Guid.NewGuid();
        var tls = new WebsiteDraftTlsChange(Certificate, 1, listeners);
        var first = WebsiteDraftWrite.Create(Actor, key, "Create", 0, "website", "sites", Routing, tls);
        var retry = WebsiteDraftWrite.Create(Actor with { TraceId = "new-trace" }, key, "Create", 0, "website", "sites", Routing,
            tls with { Listeners = [Https] });
        Assert.Equal(first.RequestSha256, retry.RequestSha256);
        listeners[0] = Http;
        Assert.Equal(Https, Assert.Single(first.Tls!.Listeners));
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)first.Tls.Listeners).Clear());
        foreach (var changed in new[] { tls with { CertificateVersion = 2 }, tls with { CertificateId = Guid.NewGuid() }, tls with { Listeners = [Http] } })
            Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor, key, "Create", 0, "website", "sites", Routing, changed).RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor, key, "Create", 0, "website", "sites", Routing).RequestSha256);
    }

    [Fact]
    public void InvalidReferencesOrUnregisteredListenersAreRejected()
    {
        var tls = new WebsiteDraftTlsChange(Certificate, 1, [Https]);
        var invalid = new[] { tls with { CertificateId = Guid.Empty }, tls with { CertificateVersion = 0 },
            tls with { Listeners = [] }, tls with { Listeners = null! }, tls with { Listeners = [Https, Https] },
            tls with { Listeners = [new("localhost", 18443)] }, tls with { Listeners = [new("::1", 19443)] } };
        foreach (var value in invalid) Assert.Throws<ArgumentException>(() => WebsiteDraftTls.Normalize(value, Routing));
        Assert.Throws<ArgumentException>(() => WebsiteDraftTls.Normalize(tls, Routing with { Hostnames = [], IsDefault = true }));
        Assert.Throws<ArgumentException>(() => WebsiteDraftTls.Normalize(new WebsiteDraftTlsSnapshot(Certificate, 1, "bad", [Https]), Routing));
    }

    [Fact]
    public void FrozenTlsRevisionsRoundTripButCannotBePublishedAsHttp()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = new WebsiteDraftSnapshot(Site, "website", "sites", Routing, 1, 1, "Draft", now, now,
            new(Certificate, 3, new string('b', 64), [Https]));
        var json = WebsiteDraftWrite.SerializeSnapshot(snapshot);
        var read = WebsiteDraftWrite.ReadSnapshot(json, WebsiteDraftWrite.Hash(json));
        Assert.Equal(json, WebsiteDraftWrite.SerializeSnapshot(read));
        Assert.Equal(3, read.Tls!.CertificateVersion);
        var sites = new[] { new WebsitePublicationSite(Guid.NewGuid(), read) };
        var frozen = WebsitePublicationData.Serialize(sites);
        Assert.Equal(3, Assert.Single(WebsitePublicationData.Read(frozen, WebsiteDraftWrite.Hash(frozen))).Draft.Tls!.CertificateVersion);
        Assert.Equal("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE", Assert.Throws<InvalidOperationException>(() =>
            WebsitePublicationData.Plan(sites, [Http, Https], [])).Message);
        var invalid = snapshot with { Tls = snapshot.Tls! with { Listeners = [new("::1", 19443)] } };
        var text = WebsiteDraftWrite.SerializeSnapshot(invalid);
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(text, WebsiteDraftWrite.Hash(text)));
    }
}
