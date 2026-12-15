using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Identity;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteHomepageTests
{
    private sealed class TestSite : IWebsiteHomepageSource, IWebsiteTrafficReader, IWebsiteHomepageGateway, IPrivilegedIdentityDirectory
    {
        public readonly TerminalActor Actor = new("owner", null, [], BffSessionValidation.Binding(new string('d', 64)), "home", null);
        public WebsiteTrafficScope Scope = new(Guid.NewGuid(), new('a', 64), new('b', 64), 2, 7, new('c', 64));
        public WebsiteHomepageObservation Response = new("Response", 404, 4, false);
        public Action? AfterCheck;
        public int Calls;
        public bool Authorized = true;
        public async Task<WebsiteHomepage> Open()
        {
            var sessions = new MemoryBffSessionStorage(TimeProvider.System);
            Assert.True(await sessions.CreateAsync(Actor.LoginBinding, Actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
            return new(new(this, sessions, TimeProvider.System), this, this, this, new(true), TimeProvider.System);
        }

        public Task<WebsiteTrafficScope?> FindAsync(string owner, Guid siteId, CancellationToken token) =>
            Task.FromResult(owner == Actor.Subject && siteId == Scope.SiteId ? Scope : null);

        public Task<WebsitePublicationSite[]> PublishedAsync(CancellationToken token)
        {
            var id = Scope.SiteId;
            var definition = StaticSiteConfiguration.Create([new(id, [new("127.0.0.1", 18080)], ["a.example", "b.example"])], []).Sites[0];
            var draft = new WebsiteDraftSnapshot(id, "主页", "whaledeck.files.sites", definition, 1, 1, "Draft",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
            return Task.FromResult<WebsitePublicationSite[]>([new(Guid.NewGuid(), draft)]);
        }

        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token) =>
            Task.FromResult(new CurrentUserDto(subject, name, [], Authorized, DateTimeOffset.UtcNow.AddHours(1)));

        public Task<WebsiteHomepageObservation> CheckAsync(TerminalActor actor, WebsiteTrafficScope scope, string sitesJson,
            int listenerIndex, int hostnameIndex, CancellationToken token)
        {
            Assert.Equal(Scope, scope);
            Assert.Equal(0, listenerIndex);
            Assert.Equal(1, hostnameIndex);
            Assert.Contains("b.example", sitesJson);
            Calls++;
            AfterCheck?.Invoke();
            return Task.FromResult(Response);
        }
    }

    [Fact]
    public async Task PublishedSiteCanServeAnErrorWithoutChangingItsVersion()
    {
        var site = new TestSite();
        var service = await site.Open();
        var result = await service.CheckAsync(site.Actor, site.Scope.SiteId, 2, 0, 1, default);
        Assert.Equal(site.Response, result.Observation);
        Assert.Equal(2, result.PublishedVersion);
        Assert.Equal(1, site.Calls);
    }

    [Fact]
    public async Task DeniesStaleOrUnregisteredSelectionsBeforeStartingARequest()
    {
        var site = new TestSite();
        var service = await site.Open();
        var id = site.Scope.SiteId;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync(site.Actor, id, 1, 0, 1, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.CheckAsync(site.Actor, Guid.NewGuid(), 2, 0, 1, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CheckAsync(site.Actor, id, 2, 1, 0, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CheckAsync(site.Actor, id, 2, 0, 2, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CheckAsync(site.Actor, id, 2, 0, -1, default));
        Assert.Equal(0, site.Calls);
    }

    [Fact]
    public async Task DropsTheResultAfterRepublishingOrRevocation()
    {
        var site = new TestSite();
        var service = await site.Open();
        site.AfterCheck = () => site.Scope = site.Scope with { Generation = new('e', 64) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync(site.Actor, site.Scope.SiteId, 2, 0, 1, default));
        site.AfterCheck = () => site.Authorized = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CheckAsync(site.Actor, site.Scope.SiteId, 2, 0, 1, default));
        Assert.Equal(2, site.Calls);
    }

    [Theory]
    [InlineData("Timeout", 200, false)]
    [InlineData("Response", null, false)]
    [InlineData("Response", 600, false)]
    [InlineData("Response", 200, true)]
    [InlineData("TlsFailed", null, false)]
    [InlineData("Unknown", null, false)]
    public async Task InconsistentResultsCannotReportHealthy(string result, int? status, bool tls)
    {
        var site = new TestSite { Response = new(result, status, 4, tls) };
        var service = await site.Open();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckAsync(site.Actor, site.Scope.SiteId, 2, 0, 1, default));
    }
}
