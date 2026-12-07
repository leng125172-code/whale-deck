using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    public async Task ManagedHostRemainsReservedWhileNoInstanceIsRegistered()
    {
        var id = Guid.NewGuid();
        var routes = new WorkspaceIdeRoutes(new()
        {
            PanelOrigin = "https://panel.example.test",
            ManagedTargets = [new(id, "https://work.example.test")]
        });

        Assert.Contains("work.example.test", routes.Hosts);
        Assert.True(routes.IsWorkspaceHost("WORK.example.test"));
        Assert.Null(routes.ForHost("work.example.test"));
        Assert.Null(routes.ForWorkspace(id));

        await using var services = new ServiceCollection().BuildServiceProvider();
        var middleware = new WorkspaceIdeMiddleware(_ => throw new InvalidOperationException("Panel route"), routes,
            new WorkspaceIdeHandoff(new EphemeralDataProtectionProvider(), TimeProvider.System),
            new WorkspaceIdeProxy(), services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var request = new DefaultHttpContext();
        request.Request.Host = new HostString("work.example.test");

        await middleware.InvokeAsync(request);

        Assert.Equal(StatusCodes.Status404NotFound, request.Response.StatusCode);
        Assert.Equal("no-store", request.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public void ManagedRouteCannotShareAWorkspaceOrHostWithAPinnedInstance()
    {
        var id = Guid.NewGuid();
        var settings = new WorkspaceIdeSettings
        {
            PanelOrigin = "https://panel.example.test",
            Targets = [new(id, Guid.NewGuid(), "https://pinned.example.test")]
        };

        settings.ManagedTargets = [new(id, "https://managed.example.test")];
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(settings));
        settings.ManagedTargets = [new(Guid.NewGuid(), "https://pinned.example.test:8443")];
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(settings));
    }

    [Fact]
    public void PreviewReservesItsOwnHostAndRequiresADistinctSlotInAManagedWorkspace()
    {
        var id = Guid.NewGuid();
        var frontend = new WorkspacePreviewRoute(id, "frontend", 1, "https://frontend.example.test");
        var settings = new WorkspaceIdeSettings
        {
            PanelOrigin = "https://panel.example.test",
            ManagedTargets = [new(id, "https://work.example.test")],
            PreviewTargets = [frontend]
        };
        var routes = new WorkspaceIdeRoutes(settings);
        Assert.True(routes.IsWorkspaceHost("frontend.example.test"));
        Assert.Null(routes.ForHost("frontend.example.test"));
        Assert.Equal(new("frontend", frontend.Origin, 1, false), Assert.Single(routes.Previews(id, true)));
        Assert.Empty(routes.Previews(Guid.NewGuid(), true));

        settings.PreviewTargets = [frontend, new(id, "backend", 1, "https://backend.example.test")];
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(settings));
        settings.PreviewTargets = [frontend with { Origin = "https://work.example.test:8443" }];
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(settings));
        settings.PreviewTargets = [frontend with { WorkspaceId = Guid.NewGuid() }];
        Assert.Throws<InvalidOperationException>(() => new WorkspaceIdeRoutes(settings));
    }

    [Fact]
    public void PreviewHandoffAndCookieBindServiceAndRunAndRejectIdeCredentials()
    {
        var clock = new AdjustableClock();
        var now = clock.GetUtcNow();
        var target = new WorkspaceSessionTarget(Guid.NewGuid(), "preview", "frontend", Guid.NewGuid(),
            Guid.NewGuid(), "https://front.example.test");
        var grant = new WorkspaceSessionGrant(Guid.NewGuid(), new string('a', 64), now.AddSeconds(30), now.AddMinutes(10));
        var protector = new WorkspaceIdeHandoff(new EphemeralDataProtectionProvider(), clock);
        var launch = protector.Create(target, grant, new string('b', 64));
        var credentials = Assert.IsType<WorkspaceIdeHandoff.Bootstrap>(protector.ReadHandoff(launch.Handoff, target));
        var cookie = protector.CreateCookie(credentials, new(grant.SessionId, now.AddSeconds(20), grant.ExpiresAtUtc));
        Assert.NotEqual(WorkspaceIdeRoutes.CookieName, WorkspaceIdeRoutes.CookieFor(target));

        foreach (var changed in new[]
                 {
                     target with { Name = "backend" }, target with { RunId = Guid.NewGuid() },
                     target with { Kind = "ide", Name = "code-server", RunId = null }
                 })
        {
            Assert.Null(protector.ReadHandoff(launch.Handoff, changed));
            Assert.Null(protector.ReadCookie(cookie, changed));
        }
    }

    [Fact]
    public async Task DesktopPairingDeniesBrowserRequestsWrongProofAndOtherRunsBeforeLoadingLogin()
    {
        var clock = new AdjustableClock();
        var protector = new WorkspaceLocalIdeCredentials(new EphemeralDataProtectionProvider(), clock);
        var now = clock.GetUtcNow();
        var target = new WorkspaceSessionTarget(Guid.NewGuid(), "ide", "desktop-ide", Guid.NewGuid(),
            Guid.NewGuid(), "https://ide.example.test");
        var grant = new WorkspaceSessionGrant(Guid.NewGuid(), new string('a', 64), now.AddSeconds(30), now.AddMinutes(10));
        var verifier = new string('b', 64);
        var challenge = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var pairing = protector.Issue(target, grant, new string('c', 64), challenge);
        var handler = new WorkspaceLocalIdeIngress(protector, null!, null!, new WorkspaceIdeProxy(), clock);
        Assert.DoesNotContain(grant.Ticket, pairing.PairingCode, StringComparison.Ordinal);

        await Reject(target, verifier, "Origin", target.Origin);
        await Reject(target, verifier, "Cookie", "whaledeck.session=fixture");
        await Reject(target, new string('d', 64));
        await Reject(target with { RunId = Guid.NewGuid() }, verifier);
        clock.Advance(TimeSpan.FromSeconds(31));
        await Reject(target, verifier);

        async Task Reject(WorkspaceSessionTarget route, string supplied, string? header = null, string? value = null)
        {
            var request = new DefaultHttpContext();
            var data = JsonSerializer.SerializeToUtf8Bytes(new { pairingCode = pairing.PairingCode, verifier = supplied });
            request.Request.Method = "POST";
            request.Request.Path = WorkspaceLocalIdeIngress.Prefix + "/redeem";
            request.Request.ContentType = "application/json";
            request.Request.ContentLength = data.Length;
            using var content = new MemoryStream(data);
            request.Request.Body = content;
            if (header is not null) request.Request.Headers[header] = value;
            await handler.InvokeAsync(request, route);
            Assert.Equal(StatusCodes.Status403Forbidden, request.Response.StatusCode);
        }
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
