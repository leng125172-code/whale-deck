using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class StaticSiteConfigurationTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly SiteListener Socket = new("0.0.0.0", 18080);

    [Fact]
    public void NamesAreCanonicalAndCallerCollectionsCannotChangeTheSnapshot()
    {
        var names = new[] { "Example.COM.", "例子.测试" };
        var listeners = new[] { Socket };
        var input = new[] { new StaticSiteDefinition(FirstId, listeners, names) };
        var configuration = StaticSiteConfiguration.Create(input, []);
        names[0] = "changed.example";
        listeners[0] = new("127.0.0.1", 8080);
        input[0] = Site(SecondId, "other.example");
        var site = Assert.Single(configuration.Sites);
        Assert.Equal(FirstId, site.Id);
        Assert.Equal(["example.com", "xn--fsqu00a.xn--0zwm56d"], site.Hostnames);
        Assert.Equal(Socket, Assert.Single(site.Listeners));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)site.Hostnames)[0] = "changed");
    }

    [Theory]
    [InlineData("example.com;return 200")]
    [InlineData("example.com\nserver_name other")]
    [InlineData("example.com\0")]
    [InlineData("*.example.com")]
    [InlineData("~.*")]
    [InlineData("$host")]
    [InlineData("http://example.com")]
    [InlineData("example.com:80")]
    [InlineData("example.com/path")]
    [InlineData("example.com ")]
    [InlineData("foo_bar.example")]
    [InlineData("-foo.example")]
    [InlineData("foo-.example")]
    [InlineData("foo..example")]
    [InlineData("example.com..")]
    [InlineData("127.1")]
    [InlineData("0177.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("fe80::1%eth0")]
    [InlineData("")]
    public void InvalidNamesCannotEnterConfiguration(string name) =>
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([Site(FirstId, name)], []));

    [Theory]
    [InlineData("localhost", 18080)]
    [InlineData("*", 18080)]
    [InlineData("127.1", 18080)]
    [InlineData("127.0.0.1;", 18080)]
    [InlineData("fe80::1%2", 18080)]
    [InlineData("::ffff:127.0.0.1", 18080)]
    [InlineData("0.0.0.0", 0)]
    [InlineData("0.0.0.0", 65536)]
    public void ListenerMustBeAnUnscopedLiteralAddressAndValidPort(string address, int port) =>
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [new(address, port)], ["example.com"])], []));

    [Fact]
    public void NamesSharingTheSameSocketAreAllowedButCanonicalAliasOverlapIsRejected()
    {
        Assert.Equal(2, StaticSiteConfiguration.Create([Site(FirstId, "one.example"), Site(SecondId, "two.example")], []).Sites.Count);
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [Site(FirstId, "EXAMPLE.com."), Site(SecondId, "example.com")], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [Socket], ["例子.测试", "xn--fsqu00a.xn--0zwm56d"])], []));
    }

    [Theory]
    [InlineData("127.0.0.1", "0.0.0.0")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::", "::1")]
    [InlineData("::1", "::")]
    public void ProtectedPanelAndIdentityListenersCannotBeShadowed(string siteAddress, string protectedAddress) =>
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [new(siteAddress, 18080)], ["different-name.example"])], [new(protectedAddress, 18080)]));

    [Fact]
    public void SpecificAddressesAndFamiliesRemainSeparateWhileWildcardOverlapIsRejected()
    {
        StaticSiteDefinition Definition(Guid id, string address) => new(id, [new(address, 18080)], ["same.example"]);
        Assert.Equal(2, StaticSiteConfiguration.Create([Definition(FirstId, "127.0.0.1"), Definition(SecondId, "127.0.0.2")], []).Sites.Count);
        Assert.Equal(2, StaticSiteConfiguration.Create([Definition(FirstId, "0.0.0.0"), Definition(SecondId, "::")], []).Sites.Count);
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [Definition(FirstId, "0.0.0.0"), Definition(SecondId, "127.0.0.1")], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [Socket, new("127.0.0.1", 18080)], ["example.com"])], []));
    }

    [Fact]
    public void DefaultRouteMustBeExplicitAndUniqueAndResourceIdsCannotRepeat()
    {
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([new(FirstId, [Socket], [])], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [Socket], [], true), new(SecondId, [Socket], [], true)], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([Site(Guid.Empty, "one.example")], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [Site(FirstId, "one.example"), Site(FirstId, "two.example")], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([new(FirstId, [Socket, Socket], ["one.example"])], []));
    }

    [Fact]
    public void ConfigurationAndPerSiteCollectionsHaveBudgets()
    {
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            Enumerable.Range(0, 513).Select(_ => Site(Guid.NewGuid(), "example.com")).ToArray(), []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([], Enumerable.Repeat(Socket, 129).ToArray()));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([new(FirstId, [], ["example.com"])], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, Enumerable.Range(1, 17).Select(port => new SiteListener("0.0.0.0", port)).ToArray(), ["example.com"])], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(
            [new(FirstId, [Socket], Enumerable.Range(1, 33).Select(n => $"site{n}.example").ToArray())], []));
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([Site(FirstId, new string('a', 64) + ".example")], []));
    }

    [Fact]
    public void MultiplyingValidBindingsAndAliasesCannotExceedTheCompleteConfigurationBudget()
    {
        var prefix = string.Join('.', Enumerable.Repeat(new string('a', 63), 3));
        var definitions = Enumerable.Range(0, 64).Select(index => new StaticSiteDefinition(Guid.NewGuid(),
            Enumerable.Range(0, 16).Select(n => new SiteListener("127.0.0.1", 20000 + index * 16 + n)).ToArray(),
            Enumerable.Range(0, 32).Select(n => $"{prefix}.{index}-{n}.example").ToArray())).ToArray();
        Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create(definitions, []));
    }

    [Fact]
    public void NamedSitesGetARejectingDefaultAndOnlyGeneratedRootsAndBoundedStaticDirectives()
    {
        var text = StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([Site(FirstId, "example.com")], []));
        Assert.Contains("listen 0.0.0.0:18080 default_server;", text);
        Assert.Contains("set $site_id unmatched;\n    return 404;", text);
        Assert.Contains("root /srv/whaledeck/sites/11111111111141118111111111111111/public;", text);
        Assert.Contains("disable_symlinks on;", text);
        Assert.Contains("autoindex off;", text);
        Assert.Contains("location ~ (^|/)\\. { return 404; }", text);
        Assert.Contains("^(GET|HEAD)$", text);
        Assert.DoesNotContain("$request_uri", text);
        Assert.DoesNotContain("$http_cookie", text);
        Assert.DoesNotContain("$remote_addr", text);
        Assert.DoesNotContain("proxy_pass", text);
    }

    [Fact]
    public void ExplicitDefaultIsRenderedFirstAndIpv6SocketOptionsAreEmittedOnlyOnce()
    {
        var socket = new SiteListener("0:0:0:0:0:0:0:1", 18080);
        var text = StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create(
            [new(FirstId, [socket], ["one.example"]), new(SecondId, [socket], ["::1"], true)], []));
        Assert.Contains("listen [::1]:18080 default_server ipv6only=on;", text);
        Assert.Contains("server_name [::1];", text);
        Assert.Equal(1, text.Split("ipv6only=on", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("unmatched", text[(text.IndexOf("  server {", StringComparison.Ordinal))..]);
        Assert.True(text.IndexOf(SecondId.ToString("N"), StringComparison.Ordinal) < text.IndexOf(FirstId.ToString("N"), StringComparison.Ordinal));
    }

    [Fact]
    public void OutputIsStableAcrossSiteAndHostnameOrder()
    {
        var first = new StaticSiteDefinition(FirstId, [Socket], ["b.example", "a.example"]);
        var second = Site(SecondId, "second.example");
        var before = StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([second, first], []));
        var after = StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create(
            [first with { Hostnames = ["a.example", "b.example"] }, second], []));
        Assert.Equal(before, after);
    }

    [Fact]
    public void DeletingTheLastSiteKeepsTheLogVariableDefinedWithoutInventingAListener()
    {
        var text = StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([], []));
        Assert.Contains("map \"\" $site_id { default unmatched; }", text);
        Assert.DoesNotContain("listen ", text);
        Assert.DoesNotContain("root ", text);
    }

    private static StaticSiteDefinition Site(Guid id, string name) => new(id, [Socket], [name]);
}
