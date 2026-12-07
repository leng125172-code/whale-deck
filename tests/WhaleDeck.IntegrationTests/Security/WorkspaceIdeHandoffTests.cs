using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Api.Development;
using WhaleDeck.Application.Development;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class WorkspaceIdeHandoffTests
{
    [Theory]
    [InlineData("https://panel.example.test:8443")]
    [InlineData("http://work.example.test")]
    [InlineData("https://user@work.example.test")]
    [InlineData("https://work.example.test/path")]
    public void RegistrationRejectsSharedHostsAndNonCanonicalHttpsOrigins(string ideOrigin)
    {
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(new()
        {
            PanelOrigin = "https://panel.example.test",
            Targets = [new(Guid.NewGuid(), Guid.NewGuid(), ideOrigin)]
        }));
    }

    [Fact]
    public void WorkspaceHostsAreUniqueEvenOnDifferentPorts()
    {
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(new()
        {
            PanelOrigin = "https://panel.example.test",
            Targets =
            [
                new(Guid.NewGuid(), Guid.NewGuid(), "https://work.example.test"),
                new(Guid.NewGuid(), Guid.NewGuid(), "https://work.example.test:8443")
            ]
        }));
    }

    [Fact]
    public void HandoffAndBrowserCookieBindTheExactWorkspaceInstanceAndHaveSeparateLifetimes()
    {
        var id = Guid.NewGuid();
        var session = Guid.NewGuid();
        var clock = new AdjustableClock();
        var before = clock.GetUtcNow();
        var routes = new WorkspaceIdeRoutes(new()
        {
            PanelOrigin = "https://panel.example.test",
            Targets = [new(id, Guid.NewGuid(), "https://work.example.test")]
        });
        var target = Assert.IsType<WorkspaceSessionTarget>(routes.ForWorkspace(id));
        var protector = new WorkspaceIdeHandoff(new EphemeralDataProtectionProvider(), clock);
        var ticket = new string('a', 64);
        var login = new string('b', 64);
        var launch = protector.Create(target, new(session, ticket, before.AddSeconds(30), before.AddMinutes(10)), login);
        Assert.Equal("https://work.example.test" + WorkspaceIdeRoutes.RedeemPath, launch.Action);
        Assert.DoesNotContain(login, launch.Handoff, StringComparison.Ordinal);
        Assert.DoesNotContain(ticket, launch.Handoff, StringComparison.Ordinal);
        Assert.Null(protector.ReadHandoff(launch.Handoff, target with { InstanceId = Guid.NewGuid() }));
        Assert.Null(protector.ReadHandoff(launch.Handoff, target with { Origin = "https://work.example.test:8443" }));
        Assert.Null(protector.ReadHandoff(launch.Handoff, target with { WorkspaceId = Guid.NewGuid() }));
        Assert.Null(protector.ReadCookie(launch.Handoff, target));

        var handoff = Assert.IsType<WorkspaceIdeHandoff.Bootstrap>(protector.ReadHandoff(launch.Handoff, target));
        var cookie = protector.CreateCookie(handoff, new(session, before.AddSeconds(20), before.AddMinutes(10)));
        Assert.Null(protector.ReadHandoff(cookie, target));
        Assert.Null(protector.ReadCookie(cookie, target with { InstanceId = Guid.NewGuid() }));
        Assert.Null(protector.ReadCookie("unprotected-cookie", target));
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(protector.ReadHandoff(launch.Handoff, target));
        Assert.Equal(session, protector.ReadCookie(cookie, target)?.SessionId);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(protector.ReadCookie(cookie, target));
    }

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}
