using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Identity;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteTrafficTests
{
    private sealed class Source : IWebsiteTrafficReader, IWebsiteTrafficGateway, IPrivilegedIdentityDirectory
    {
        public readonly TerminalActor Actor = new("owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "traffic", null);
        public WebsiteTrafficScope Scope = new(Guid.NewGuid(), new('a', 64), new('b', 64), 1, 2, new('c', 64));
        public WebsiteVisit[] Sample = [];
        public bool Administrator = true;
        public Action? WhenRead;
        public int Reads;
        public async Task<WebsiteTraffic> Service()
        {
            var sessions = new MemoryBffSessionStorage(TimeProvider.System);
            Assert.True(await sessions.CreateAsync(Actor.LoginBinding, Actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
            return new(new(this, sessions, TimeProvider.System), this, this, new(true), TimeProvider.System);
        }
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token) =>
            Task.FromResult(new CurrentUserDto(subject, name, [], Administrator, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<WebsiteTrafficScope?> FindAsync(string owner, Guid siteId, CancellationToken token) =>
            Task.FromResult(owner == Actor.Subject && siteId == Scope.SiteId ? Scope : null);
        public Task<IReadOnlyList<WebsiteVisit>> ReadAsync(TerminalActor actor, WebsiteTrafficScope scope, CancellationToken token)
        {
            Reads++;
            WhenRead?.Invoke();
            return Task.FromResult<IReadOnlyList<WebsiteVisit>>(Sample);
        }
    }

    [Fact]
    public async Task AggregatesEveryMatchingRecordButBoundsDetailsAndKeepsLatestFirst()
    {
        var f = new Source();
        var service = await f.Service();
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        f.Sample = [.. Enumerable.Range(1, 60).Select(n => new WebsiteVisit(now.AddSeconds(-n), 200, n, n)),
            new(now.AddHours(-2), 404, 1024, 400), new(now, 503, 100, 200), new(now.AddHours(2), 500, 1, 1)];
        var result = await service.ReadAsync(f.Actor, f.Scope.SiteId, 1, 2, null, default);
        Assert.Equal(60, result.Requests);
        Assert.Equal(50, result.Recent.Count);
        Assert.Equal(1830, result.BodyBytes);
        Assert.Equal(30.5M, result.AverageMs);
        Assert.Equal(1, result.Recent[0].DurationMs);
        var all = await service.ReadAsync(f.Actor, f.Scope.SiteId, 6, null, null, default);
        Assert.Equal(62, all.Requests);
        Assert.Equal(1, all.ClientErrors);
        Assert.Equal(1, all.ServerErrors);
        var exact = await service.ReadAsync(f.Actor, f.Scope.SiteId, 6, null, 404, default);
        Assert.Equal(404, exact.Status);
        Assert.Equal(404, Assert.Single(exact.Recent).Status);
        var empty = await service.ReadAsync(f.Actor, f.Scope.SiteId, 1, 4, null, default);
        Assert.Null(empty.AverageMs);
        Assert.Empty(empty.Recent);
    }

    [Fact]
    public async Task RefusesUnknownSitesAndInvalidRangesBeforeReadingLogs()
    {
        var f = new Source();
        var service = await f.Service();
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 6, 4, 404, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 6, null, 600, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ReadAsync(f.Actor, Guid.NewGuid(), 1, null, null, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 48, null, null, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 6, 6, null, default));
        Assert.Equal(0, f.Reads);
    }

    [Fact]
    public async Task DiscardsResultsIfRuntimeOrCurrentAuthorityChangesDuringLookup()
    {
        var f = new Source();
        var service = await f.Service();
        f.WhenRead = () => f.Scope = f.Scope with { HostVersion = f.Scope.HostVersion + 1 };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 1, null, null, default));
        f.WhenRead = () => f.Administrator = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(f.Actor, f.Scope.SiteId, 1, null, null, default));
        Assert.Equal(2, f.Reads);
    }
}
