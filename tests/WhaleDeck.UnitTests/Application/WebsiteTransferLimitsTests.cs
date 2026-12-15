using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteTransferLimitsTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly SiteListener Listener = new("127.0.0.1", 8088);
    private static StaticSiteDefinition Definition => new(Site, [Listener], ["first.example"]);

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(65536, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 1048577)]
    public void RejectOutOfBoundsBeforeRendering(int requests, int rate)
    {
        var site = Definition with { TransferLimits = new(requests, rate) };
        var invalid = Assert.Throws<ArgumentException>(() => StaticSiteConfiguration.Create([site], []));
        Assert.Equal("WEBSITE_TRANSFER_LIMITS_INVALID", invalid.Message);
    }

    [Fact]
    public void OnlyConfiguredLocationsAreLimitedAcrossBindings()
    {
        var other = new StaticSiteDefinition(Guid.Parse("22222222-2222-4222-8222-222222222222"), [Listener], ["other.example"]);
        var limits = new WebsiteTransferLimits(65535, 1048576);
        var limited = Definition with { Listeners = [Listener, new("127.0.0.1", 8089)], TransferLimits = limits };
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([limited, other], []));
        Assert.Equal(limits, plan.ContainerConfiguration.Sites.Single(s => s.Id == Site).TransferLimits);
        Assert.Equal(1, plan.Include.Split("limit_conn_zone $site_id zone=website_requests:128k;", StringSplitOptions.None).Length - 1);
        var servers = plan.Include.Split("  server {", StringSplitOptions.None).Skip(1).ToArray();
        Assert.Equal(2, servers.Count(x => x.Contains("server_name first.example;", StringComparison.Ordinal)));
        foreach (var server in servers)
        {
            if (server.Contains("server_name first.example;", StringComparison.Ordinal))
            {
                Assert.Contains("set $site_id " + Site.ToString("N") + ";", server, StringComparison.Ordinal);
                Assert.Contains("limit_conn website_requests 65535;", server, StringComparison.Ordinal);
                Assert.Contains("limit_conn_status 429;", server, StringComparison.Ordinal);
                Assert.Contains("limit_rate 1048576k;", server, StringComparison.Ordinal);
            }
            else Assert.DoesNotContain("limit_", server, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LimitsAreBoundToDraftAndGenerationAndAnExplicitResetRestoresOriginalConfiguration()
    {
        var actor = new TerminalActor("owner", null, [], new string('a', 64), "trace", null);
        var key = Guid.NewGuid();
        WebsiteDraftWrite Write(WebsiteTransferLimits? value) => WebsiteDraftWrite.Create(actor, key, "Create", 0,
            "网站", "site-content", Definition with { TransferLimits = value });
        var original = Write(null);
        var limited = Write(new(2, 64));
        var cleared = Write(new(0, 0));
        Assert.NotEqual(original.RequestSha256, limited.RequestSha256);
        Assert.NotEqual(limited.RequestSha256, Write(new(2, 63)).RequestSha256);
        Assert.NotEqual(cleared.RequestSha256, original.RequestSha256);
        var now = DateTimeOffset.UtcNow;
        var draft = new WebsiteDraftSnapshot(Site, "网站", "site-content", original.Routing, 1, 1, "Draft", now, now);
        var previous = WebsiteDraftWrite.SerializeSnapshot(draft);
        Assert.DoesNotContain("transferLimits", previous, StringComparison.Ordinal);
        Assert.Equal(previous, WebsiteDraftWrite.SerializeSnapshot(WebsiteDraftWrite.ReadSnapshot(previous, WebsiteDraftWrite.Hash(previous))));
        var json = WebsiteDraftWrite.SerializeSnapshot(draft with { Routing = limited.Routing });
        Assert.Equal(limited.Routing.TransferLimits, WebsiteDraftWrite.ReadSnapshot(json, WebsiteDraftWrite.Hash(json)).Routing.TransferLimits);
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(json, WebsiteDraftWrite.Hash(previous)));
        static StaticSiteRuntimePlan Plan(WebsiteDraftWrite write) =>
            StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([write.Routing], []));
        Assert.NotEqual(Plan(original).Generation, Plan(limited).Generation);
        Assert.NotEqual(Plan(limited).Generation, Plan(Write(new(1, 64))).Generation);
        Assert.NotEqual(Plan(limited).Generation, Plan(Write(new(2, 65))).Generation);
        Assert.Equal(Plan(original).Generation, Plan(cleared).Generation);
        Assert.Equal(Plan(original).Include, Plan(cleared).Include);
        Assert.DoesNotContain("limit_rate ", Plan(Write(new(2, 0))).Include, StringComparison.Ordinal);
        Assert.DoesNotContain("limit_conn", Plan(Write(new(0, 64))).Include, StringComparison.Ordinal);
    }

    [Fact]
    public void RuntimeRequiresExplicitSupportAndCurrentProtocol()
    {
        var caps = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsitePublicationBinding.TransferLimitsProtocolMinor };
        caps.Capabilities.Add(WebsitePublicationBinding.Capability);
        Assert.False(WebsitePublicationBinding.SupportsTransferLimits(caps));
        caps.Capabilities.Add(WebsitePublicationBinding.TransferLimitsCapability);
        Assert.True(WebsitePublicationBinding.SupportsTransferLimits(caps));
        caps.ProtocolMinor--;
        Assert.False(WebsitePublicationBinding.SupportsTransferLimits(caps));
        caps.ProtocolMinor++;
        caps.Capabilities.Remove(WebsitePublicationBinding.Capability);
        Assert.False(WebsitePublicationBinding.SupportsTransferLimits(caps));
    }
}
