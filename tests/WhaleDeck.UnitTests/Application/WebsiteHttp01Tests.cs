using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteHttp01Tests
{
    private static readonly SiteListener Web = new("0.0.0.0", 80);
    private static readonly Guid Site = Guid.NewGuid();
    private static StaticSiteDefinition Enabled => new(Site, [Web], ["www.example.test"]) { AllowHttp01 = true };
    private static WebsiteDraftSnapshot Draft(StaticSiteDefinition routing) =>
        new(Site, "验证", "sites", routing, 1, 1, "Draft", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private static StaticSiteRuntimePlan Plan(StaticSiteDefinition site) =>
        StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([site], []));

    [Fact]
    public void OldDraftDoesNotOptInAndAChangeRequiresANewGeneration()
    {
        var old = Enabled with { AllowHttp01 = false };
        var json = WebsiteDraftWrite.SerializeSnapshot(Draft(old));
        Assert.DoesNotContain("allowHttp01", json);
        var restored = WebsiteDraftWrite.ReadSnapshot(json, WebsiteDraftWrite.Hash(json));
        Assert.False(restored.Routing.AllowHttp01);
        Assert.Equal(json, WebsiteDraftWrite.SerializeSnapshot(restored));
        var before = Plan(restored.Routing);
        Assert.DoesNotContain("http01.sock", before.Include);
        var updated = WebsiteDraftWrite.SerializeSnapshot(Draft(Enabled));
        var after = Plan(WebsiteDraftWrite.ReadSnapshot(updated, WebsiteDraftWrite.Hash(updated)).Routing);
        Assert.NotEqual(before.Generation, after.Generation);
        Assert.Equal(before.TopologySha256, after.TopologySha256);
        Assert.Contains("http01.sock", after.Include);
        Assert.Contains(after.Generation, after.Include);
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(updated, WebsiteDraftWrite.Hash(json)));
    }

    [Fact]
    public void RequiresPlainHttpAndLiteralDomainNames()
    {
        WebsiteHttp01.RequireSelection(Enabled, null);
        Assert.Throws<ArgumentException>(() => WebsiteHttp01.RequireSelection(Enabled, [Web]));
        foreach (var invalid in new StaticSiteDefinition[]
        {
            Enabled with { Listeners = [new("127.0.0.1", 80)] },
            Enabled with { Listeners = [new("::1", 80)] },
            Enabled with { Listeners = [new("::", 8080)] },
            Enabled with { Hostnames = [], IsDefault = true },
            Enabled with { Hostnames = ["192.0.2.3"] },
            Enabled with { Hostnames = ["*.example.test"] },
            Enabled with { Hostnames = Enumerable.Range(0, 17).Select(i => $"host{i}.example.test").ToArray() }
        }) Assert.Throws<ArgumentException>(() => WebsiteHttp01.RequireSelection(invalid, null));
    }

    [Fact]
    public void OnlyTheCurrentPublicationCanAuthorizeAChallenge()
    {
        var request = new WebsiteAcmeRequest(Guid.NewGuid(), Site, 2, Guid.NewGuid(), 0, ["www.example.test"], null);
        var published = Draft(Enabled);
        var status = new WebsitePublicationStatus(Draft(Enabled with { Hostnames = ["new.example.test"] }), 2, 3, published, false, null, null);
        var runtime = new WebsiteRuntimeView(true, [Web], true);
        WebsiteHttp01.RequirePublished(status, runtime, request);
        foreach (var stale in new WebsitePublicationStatus[]
        {
            status with { PublishedDraft = null }, status with { HostBusy = true }, status with { PublishedVersion = 3 },
            status with { PublishedDraft = published with { SiteId = Guid.NewGuid() } },
            status with { PublishedDraft = Draft(Enabled with { AllowHttp01 = false }) },
            status with { PublishedDraft = published with { Tls = new(Guid.NewGuid(), 1, new string('a', 64), [Web]) } }
        }) Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequirePublished(stale, runtime, request));
        Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequirePublished(status, runtime with { Allocation = [] }, request));
        Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequirePublished(status, runtime with { SupportsTls = false }, request));
        Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequirePublished(status, runtime, request with { Domains = ["new.example.test"] }));
    }

    [Fact]
    public void ChallengeRequiresMatchingSiteDomainAndKeyAuthorization()
    {
        var plan = Plan(Enabled);
        var token = new string('X', 43);
        var challenge = new WebsiteAcmeChallenge(Enabled.Hostnames[0], token, token + "." + new string('z', 43));
        WebsiteHttp01.RequireRoute(plan, Site, challenge);
        Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequireRoute(plan, Guid.NewGuid(), challenge));
        Assert.Throws<InvalidOperationException>(() => WebsiteHttp01.RequireRoute(plan, Site, challenge with { Hostname = "other.example.test" }));
        Assert.Throws<ArgumentException>(() => WebsiteHttp01.RequireRoute(plan, Site, challenge with { Token = token + "/" }));
        Assert.Throws<ArgumentException>(() => WebsiteHttp01.RequireRoute(plan, Site, challenge with { KeyAuthorization = token + "." + token + "Z" }));
        Assert.Throws<ArgumentException>(() => WebsiteHttp01.RequireRoute(plan, Site, challenge with { Token = new string('z', 43) }));
    }
}
