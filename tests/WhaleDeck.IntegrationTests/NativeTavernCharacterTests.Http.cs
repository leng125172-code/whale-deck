using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private const string CookieName = "tavern-test-session";
    private const string CsrfHeader = "X-XSRF-TOKEN";

    [NativeTavernPostgresFact]
    public async Task HttpUsesBffSessionSameOriginCsrfAndCurrentOwnership()
    {
        var directory = new Directory();
        var protection = new EphemeralDataProtectionProvider();
        var storage = new MemoryBffSessionStorage(TimeProvider.System);
        var tickets = new ServerSideTicketStore(storage, protection, TimeProvider.System);
        var format = new TicketDataFormat(protection.CreateProtector("tavern-http"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddDbContext<PlatformDbContext>(options => options.UseNpgsql(Connection()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
        builder.Services.AddSingleton<ILoginSessionRegistry>(storage);
        builder.Services.AddSingleton(new TavernAccessPolicy(UseGroup.ToString("D")));
        builder.Services.AddScoped<ITavernCharacterRepository, TavernCharacterRepository>();
        builder.Services.AddScoped<TavernCharacters>();
        builder.Services.AddScoped<TerminalCookieIdentity>();
        builder.Services.AddAuthentication(CookieScheme).AddCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.TicketDataFormat = format;
            options.SessionStore = tickets;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(options => options.HeaderName = CsrfHeader);
        builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
            .AddApplicationPart(typeof(TavernCharactersController).Assembly);
        await using var app = builder.Build();
        app.UseExceptionHandler(error => error.Run(TraceAndErrors.WriteProblemAsync));
        app.UseAuthentication();
        app.Use(SameOriginWriteProtection.InvokeAsync);
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapControllers();
        app.MapGet("/test/csrf", (IAntiforgery antiforgery, HttpContext context) =>
            Results.Json(new CsrfToken(antiforgery.GetAndStoreTokens(context).RequestToken!))).RequireAuthorization();
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync();
        await app.StartAsync();
        var origin = new Uri(Assert.Single(app.Urls));
        using var anonymous = new HttpClient { BaseAddress = origin };
        using var owner = await TavernClient(origin, "tavern-http-owner", tickets, format);
        using var other = await TavernClient(origin, "tavern-http-other", tickets, format);
        using var denied = await TavernClient(origin, "tavern-c", tickets, format);
        var id = Guid.NewGuid();
        var path = "/api/v1/tavern/characters/" + id.ToString("D");
        var command = new SaveTavernCharacter(0, new("角色", "私有", null, null, null, [], null));
        owner.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
        using (var response = await anonymous.GetAsync(path))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, command))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var csrf = Assert.IsType<CsrfToken>(await owner.GetFromJsonAsync<CsrfToken>("/test/csrf"));
        owner.DefaultRequestHeaders.Add(CsrfHeader, csrf.Token);
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            crossOrigin.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(crossOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await owner.PutAsJsonAsync(path, command))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(id, (await response.Content.ReadFromJsonAsync<TavernCharacter>())!.Id);
        }
        using (var response = await other.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var concurrent = await Task.WhenAll(
            owner.PutAsJsonAsync(path, new SaveTavernCharacter(1, command.Draft with { Name = "甲" })),
            owner.PutAsJsonAsync(path, new SaveTavernCharacter(1, command.Draft with { Name = "乙" })));
        try
        {
            Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(2L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);
        }
        finally
        {
            foreach (var response in concurrent) response.Dispose();
        }
        directory.RevokedSubject = "tavern-http-owner";
        using (var response = await owner.GetAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static async Task<HttpClient> TavernClient(Uri origin, string subject, ServerSideTicketStore store, TicketDataFormat format)
    {
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], CookieScheme)),
            new() { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, CookieScheme);
        var key = await store.StoreAsync(ticket);
        var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", key)], CookieScheme)), new(), CookieScheme);
        var cookies = new CookieContainer();
        cookies.Add(origin, new Cookie(CookieName, format.Protect(reference)));
        return new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = origin };
    }

    public sealed record CsrfToken(string Token);
}
