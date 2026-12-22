using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.IntegrationTests.Api;

internal static class LocalImageDetailsHttp
{
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    internal static async Task CheckAsync(AgentGateway gateway, LocalImageDetailsDto details, CancellationToken token)
    {
        var directory = new DirectoryIdentity();
        var tickets = new TicketDataFormat(new EphemeralDataProtectionProvider().CreateProtector("wd-image-http"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IIdentityDirectory>(directory);
        builder.Services.AddScoped<IAuthorizationHandler, AdministratorAuthorizationHandler>();
        builder.Services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "wd-image-test";
            options.TicketDataFormat = tickets;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorizationBuilder().AddPolicy("Administrator",
            policy => policy.RequireAuthenticatedUser().AddRequirements(new AdministratorRequirement()));
        builder.Services.AddControllers().AddApplicationPart(typeof(ManagementController).Assembly).AddControllersAsServices();
        builder.Services.AddTransient(_ => new ManagementController(gateway, gateway, null!, directory, null!, null!, null!, null!, null!, null!));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync(token);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new Uri(app.Urls.Single())
        };
        var path = "/api/v1/images/details?resourceId=" + Uri.EscapeDataString("image:" + details.ImageId);
        using var anonymous = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        SignIn("reader");
        using var member = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        SignIn("administrator");
        using var admin = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.True(admin.Headers.CacheControl?.NoStore);
        var body = await admin.Content.ReadFromJsonAsync<LocalImageDetailsDto>(token);
        Assert.NotNull(body);
        Assert.Equal(details.ImageId, body.ImageId);
        Assert.Equal(details.Tags, body.Tags);
        Assert.Equal(details.RepoDigests, body.RepoDigests);
        Assert.Equal(details.Containers, body.Containers);
        directory.Revoked = true;
        using var revoked = await client.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);

        void SignIn(string subject)
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], Scheme));
            var ticket = tickets.Protect(new AuthenticationTicket(principal, Scheme));
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", "wd-image-test=" + ticket);
        }
    }

    private sealed class DirectoryIdentity : IIdentityDirectory
    {
        public bool Revoked { get; set; }

        public Task<CurrentUserDto> ResolveCurrentAsync(string subject, string? name, IReadOnlyCollection<string> claimGroups,
            CancellationToken cancellationToken) =>
            Task.FromResult(new CurrentUserDto(subject, name, claimGroups, subject == "administrator" && !Revoked,
                DateTimeOffset.UtcNow.AddMinutes(1)));

        public Task<IReadOnlyCollection<ManagedResourceDto>> ListUsersAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<ManagedResourceDto>> ListGroupsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<ManagedResourceDto>> ListSsoApplicationsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
