using Microsoft.AspNetCore.Http;
using WhaleDeck.Api.Options;
using WhaleDeck.Api.Security;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class PortableOidcAddressTests
{
    [Theory]
    [InlineData("http", "panel.example.test", 8080, "http://panel.example.test:8080", "internal")]
    [InlineData("https", "panel.example.test", 8443, "https://panel.example.test:8443", "internal")]
    [InlineData("https", "panel.example.test", 9443, "https://panel.example.test:8443", "external")]
    [InlineData("http", "panel.example.test", 8443, "https://panel.example.test:8443", "external")]
    public void ExplicitPanelOriginSelectsItsProfileIndependentlyOfIdentityHost(string scheme, string host, int port, string panel, string expected)
    {
        var request = Request(host); request.Scheme = scheme; request.Host = new HostString(host, port);
        Assert.Equal(expected, OidcChallengeBehavior.SelectNetwork(request, "http://identity.example.test:8081/application/o/whaledeck-internal/", panel));
    }

    [Fact]
    public void ExplicitPanelHostsAreIncludedAndInvalidPanelPathsFailClosed()
    {
        var settings = new OidcSettings
        {
            Internal = new() { Authority = "http://identity-a.example.test:8081/application/o/whaledeck-internal/", PanelOrigin = "http://panel-a.example.test:8080" },
            External = new() { Authority = "http://identity-b.example.test:8081/application/o/whaledeck-external/", PanelOrigin = "http://panel-b.example.test:8080" }
        };
        var hosts = OidcBrowserAddress.IncludeConfiguredHosts("localhost", settings).Split(';');
        Assert.Equal(5, hosts.Length); Assert.Contains("panel-a.example.test", hosts); Assert.Contains("panel-b.example.test", hosts);
        Assert.False(OidcBrowserAddress.IsValidPanelOrigin("http://panel.example.test:8080/private/path"));
        Assert.False(OidcBrowserAddress.IsValidPanelOrigin("http://panel.example.test:8080?token=synthetic"));
    }

    [Theory]
    [InlineData("10.32.4.7", "10.32.4.7", "internal")]
    [InlineData("10.32.4.7", "10.32.4.8", "external")]
    [InlineData("panel.example.test", "PANEL.EXAMPLE.TEST", "internal")]
    [InlineData("[2001:db8::42]", "[2001:db8::42]", "internal")]
    public void NetworkAndChallengeFollowConfiguredInternalIdentity(string configured, string requested, string expected)
    {
        var request = Request(requested);
        var authority = $"http://{configured}:8081/application/o/whaledeck-internal/";
        Assert.Equal(expected, OidcChallengeBehavior.SelectNetwork(request, authority));
        Assert.Equal(expected == "internal" ? "AuthentikInternal" : "AuthentikExternal", OidcChallengeBehavior.SelectChallengeScheme(request, authority));
        request.Path = "/api/v1/auth/me";
        Assert.Equal("Cookies", OidcChallengeBehavior.SelectChallengeScheme(request, authority));
    }

    [Theory]
    [InlineData("http://10.32.4.7:9081", "10.32.4.7", "http://10.32.4.7:9081/authorize/?state=opaque")]
    [InlineData("http://10.32.4.7:9081", "10.32.4.8", "http://10.32.4.8:9081/authorize/?state=opaque")]
    [InlineData("http://10.32.4.7:8081", "other-machine.local", "http://other-machine.local:8081/authorize/?state=opaque")]
    [InlineData("https://identity.example.test", "identity.example.test", "https://identity.example.test/authorize/?state=opaque")]
    [InlineData("https://identity.example.test", "panel.example.test", "https://identity.example.test/authorize/?state=opaque")]
    [InlineData("http://[2001:db8::42]:8081", "[2001:db8::43]", "http://[2001:db8::43]:8081/authorize/?state=opaque")]
    public void BrowserRedirectUsesConfiguredIdentityPortAndTrustedHost(string origin, string host, string expected)
    {
        var request = Request(host);
        var originalHost = request.Host;
        var address = OidcBrowserAddress.Resolve(request, origin + "/authorize/?state=opaque", origin + "/application/o/whaledeck-external/", "other-machine.local;panel.example.test");
        Assert.Equal(expected, address);
        Assert.Equal(originalHost, request.Host);
    }

    [Theory]
    [InlineData("http://user:synthetic@identity.example.test/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://0.0.0.0:8081/")]
    [InlineData("http://[::]:8081/")]
    [InlineData("http://identity.example.test:0/")]
    [InlineData("http://identity.example.test/?token=synthetic")]
    [InlineData("http://identity.example.test/#fragment")]
    [InlineData("http://identity.example.test./")]
    [InlineData(" http://identity.example.test/")]
    public void InvalidConfiguredAuthorityIsRejectedBeforeRedirect(string authority)
    {
        Assert.False(OidcBrowserAddress.IsValidAuthority(authority));
        Assert.Throws<InvalidOperationException>(() => OidcBrowserAddress.Resolve(Request("10.32.4.7"), "http://10.32.4.7:8081/authorize/", authority, null));
    }

    [Fact]
    public void HostsAreAddedExplicitlyWithoutLosingExistingHostRestrictions()
    {
        var hosts = OidcBrowserAddress.IncludeConfiguredHosts("localhost;existing.local", new OidcSettings
        {
            Internal = new() { Authority = "http://10.32.4.7:8081/application/o/whaledeck-internal/" },
            External = new() { Authority = "https://identity.example.test/application/o/whaledeck-external/" }
        }).Split(';');
        Assert.Equal(4, hosts.Length);
        Assert.Contains("localhost", hosts); Assert.Contains("existing.local", hosts);
        Assert.Contains("10.32.4.7", hosts); Assert.Contains("identity.example.test", hosts);
        Assert.DoesNotContain("*", hosts);
    }

    [Fact]
    public void UnknownHostOrDiscoveryOriginCannotRedirectBrowser()
    {
        const string authority = "http://identity.example.test:8081/application/o/whaledeck-external/";
        Assert.Throws<InvalidOperationException>(() => OidcBrowserAddress.Resolve(Request("unapproved.example.test"), "http://identity.example.test:8081/authorize/", authority, "*.example.test"));
        Assert.Throws<InvalidOperationException>(() => OidcBrowserAddress.Resolve(Request("10.32.4.7"), "http://unapproved.example.test:8081/authorize/", authority, null));
        Assert.Throws<InvalidOperationException>(() => OidcBrowserAddress.Resolve(Request("0.0.0.0"), "http://identity.example.test:8081/authorize/", authority, null));
    }

    private static HttpRequest Request(string host)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host, 8080); context.Request.Scheme = "http";
        context.Request.Path = "/api/v1/auth/login";
        return context.Request;
    }
}
