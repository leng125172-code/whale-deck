using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteHttpsRedirectTests
{
    private static readonly Guid Site = Guid.NewGuid();
    private static readonly Guid Certificate = Guid.NewGuid();
    private static readonly SiteListener Plain = new("0.0.0.0", 80);
    private static readonly SiteListener Secure = new("0.0.0.0", 8443);
    private static readonly WebsiteHttpsRedirect Redirect = new("www.example.com", 8443, 307);
    private static StaticSiteDefinition Definition => new(Site, [Plain, Secure], ["www.example.com", "alias.example.com"])
    {
        HttpsRedirect = Redirect,
        AllowHttp01 = true
    };

    private static StaticSiteRuntimePlan Bound(StaticSiteDefinition site, SiteListener secure)
    {
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([site], []));
        return plan.WithTlsReferences([new(Site, new(Certificate, 1, new string('b', 64), [secure]))]);
    }

    [Theory]
    [InlineData(307, 443, "https://www.example.com$request_uri")]
    [InlineData(308, 8443, "https://www.example.com:8443$request_uri")]
    public void OnlyPlainListenerRedirectsAndChallengeRouteIsKept(int status, int port, string location)
    {
        var secure = Secure with { Port = port };
        var site = Definition with { Listeners = [Plain, secure], HttpsRedirect = Redirect with { Port = port, StatusCode = status } };
        var plan = Bound(site, secure);
        var servers = plan.Include.Split("  server {", StringSplitOptions.None)
            .Where(s => s.Contains("server_name alias.example.com www.example.com;", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, servers.Length);
        var plain = Assert.Single(servers, s => !s.Contains("ssl_certificate ", StringComparison.Ordinal));
        var tls = Assert.Single(servers, s => s.Contains("ssl_certificate ", StringComparison.Ordinal));
        Assert.Contains($"location / {{ return {status} {location}; }}", plain, StringComparison.Ordinal);
        Assert.Contains("location ^~ /.well-known/acme-challenge/", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("try_files", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", tls, StringComparison.Ordinal);
        Assert.Contains("try_files", tls, StringComparison.Ordinal);
        Assert.NotEqual(plan.Generation, Bound(site with { HttpsRedirect = null }, secure).Generation);
        Assert.NotEqual(plan.Generation, Bound(site with { HttpsRedirect = site.HttpsRedirect with { Hostname = "alias.example.com" } }, secure).Generation);
    }

    [Theory]
    [InlineData("other.example.com", 8443, 307)]
    [InlineData("www.example.com/path", 8443, 308)]
    [InlineData("", 0, 307)]
    [InlineData("www.example.com", 8443, 301)]
    [InlineData("www.example.com", 443, 308)]
    [InlineData("www.example.com", 80, 307)]
    [InlineData("www.example.com", 8443, 0)]
    [InlineData("www.example.com", 65536, 307)]
    public void OnlyExactPublishedNamesAndTlsPortsAreAllowed(string hostname, int port, int code)
    {
        var site = Definition with { HttpsRedirect = new(hostname, port, code) };
        Assert.Equal("WEBSITE_HTTPS_REDIRECT_INVALID", Assert.Throws<ArgumentException>(() => Bound(site, Secure)).Message);
    }

    [Fact]
    public void DraftAndRuntimeRejectMissingOrAmbiguousDestinations()
    {
        var actor = new TerminalActor("owner", null, [], new string('a', 64), "trace", null);
        var key = Guid.NewGuid();
        WebsiteDraftWrite Write(StaticSiteDefinition d, WebsiteDraftTlsChange? tls) =>
            WebsiteDraftWrite.Create(actor, key, "Create", 0, "站点", "site-content", d with { AllowHttp01 = false }, tls);
        var selected = new WebsiteDraftTlsChange(Certificate, 1, [Secure]);
        Assert.Throws<ArgumentException>(() => Write(Definition, null));
        Assert.Throws<ArgumentException>(() => Write(Definition, selected with { Listeners = [Plain, Secure] }));
        var duplicatePort = new SiteListener("::1", Secure.Port);
        Assert.Throws<ArgumentException>(() => Write(Definition with { Listeners = [Plain, Secure, duplicatePort] }, selected));
        Assert.NotEqual(Write(Definition, selected).RequestSha256,
            Write(Definition with { HttpsRedirect = Redirect with { StatusCode = 308 } }, selected).RequestSha256);
        var unset = Write(Definition with { HttpsRedirect = null }, null);
        var reset = Write(Definition with { HttpsRedirect = new("", 0, 0) }, null);
        Assert.NotEqual(unset.RequestSha256, reset.RequestSha256);
        Assert.Equal(Bound(unset.Routing, Secure).Generation, Bound(reset.Routing, Secure).Generation);
        var now = DateTimeOffset.UtcNow;
        var old = new WebsiteDraftSnapshot(Site, "站点", "site-content", unset.Routing, 1, 1, "Draft", now, now);
        Assert.DoesNotContain("httpsRedirect", WebsiteDraftWrite.SerializeSnapshot(old), StringComparison.Ordinal);
        var bad = WebsiteDraftWrite.SerializeSnapshot(old with { Routing = Definition with { AllowHttp01 = false } });
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(bad, WebsiteDraftWrite.Hash(bad)));
    }

    [Fact]
    public void RequiresTlsAndExplicitProtocolSupport()
    {
        var caps = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsitePublicationBinding.HttpsRedirectProtocolMinor };
        caps.Capabilities.Add(WebsitePublicationBinding.HttpsRedirectCapability);
        Assert.False(WebsitePublicationBinding.SupportsHttpsRedirect(caps));
        caps.Capabilities.Add(WebsitePublicationBinding.Capability);
        caps.Capabilities.Add(WebsiteCertificateStageBinding.Capability);
        caps.Capabilities.Add(WebsiteTlsPublicationBinding.Capability);
        Assert.True(WebsitePublicationBinding.SupportsHttpsRedirect(caps));
        caps.ProtocolMinor--;
        Assert.False(WebsitePublicationBinding.SupportsHttpsRedirect(caps));
    }
}
