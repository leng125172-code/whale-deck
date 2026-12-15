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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    private sealed class RpcWarnings : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == 1843) Entries.Enqueue(formatter(state, exception) + exception);
        }
        public void Dispose() { }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private ServerSideTicketStore _store = null!;
        public RpcWarnings Warnings { get; } = new();
        public Backend Backend { get; } = new();
        public Directory Directory { get; } = new();
        public CertificateBackend Certificates { get; } = new();
        public string? LastLoginKey { get; private set; }
        public static async Task<Fixture> Start(bool enabled = true, DbContextOptions<PlatformDbContext>? certificateDatabase = null,
            IDataProtectionProvider? orderProtection = null, IWebsiteAcmeClient? acme = null, IWebsiteHttp01Gateway? gateway = null)
        {
            var fixture = new Fixture(); var protection = new EphemeralDataProtectionProvider();
            var sessions = new MemoryBffSessionStorage(TimeProvider.System);
            fixture._store = new(sessions, protection, TimeProvider.System);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders().AddProvider(fixture.Warnings); builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddDataProtection();
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
            {
                options.Cookie.Name = "whaledeck.session"; options.SessionStore = fixture._store;
                options.TicketDataFormat = new TicketDataFormat(protection.CreateProtector("website-http-fixture-cookie"));
                options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
                options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
            });
            builder.Services.AddAuthorization(options => options.AddPolicy("Administrator", policy =>
                policy.RequireAuthenticatedUser().RequireClaim("groups", "administrators")));
            builder.Services.AddAntiforgery(options => options.HeaderName = "X-XSRF-TOKEN");
            builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
                .AddApplicationPart(typeof(WebsitesController).Assembly);
            builder.Services.AddSingleton<TerminalCookieIdentity>();
            fixture.Backend.Protector = new WebsitePublicationPlanProtector(protection);
            builder.Services.AddSingleton(new WebsiteManagement(new(enabled), new(fixture.Directory, sessions, TimeProvider.System),
                fixture.Backend, fixture.Backend, fixture.Backend, fixture.Backend, fixture.Backend.Protector, fixture.Backend));
            if (certificateDatabase is null)
            {
                builder.Services.AddSingleton(new WebsiteCertificateManagement(new(fixture.Directory, sessions, TimeProvider.System),
                    fixture.Certificates, new WebsiteCertificateKeyProtector(protection), TimeProvider.System));
                builder.Services.AddSingleton(new WebsiteCertificateInspection(new(fixture.Directory, sessions, TimeProvider.System),
                    fixture.Certificates, new(TimeProvider.System)));
            }
            else
            {
                builder.Services.AddScoped<PlatformDbContext>(_ => new(certificateDatabase));
                builder.Services.AddSingleton<IWebsiteCertificateKeyProtector>(new WebsiteCertificateKeyProtector(orderProtection ?? protection));
                builder.Services.AddScoped<IWebsiteCertificateRepository>(provider => new WebsiteCertificateRepository(
                    provider.GetRequiredService<PlatformDbContext>(), provider.GetRequiredService<IWebsiteCertificateKeyProtector>(), TimeProvider.System));
                builder.Services.AddScoped(provider => new WebsiteCertificateManagement(new(fixture.Directory, sessions, TimeProvider.System),
                    provider.GetRequiredService<IWebsiteCertificateRepository>(), provider.GetRequiredService<IWebsiteCertificateKeyProtector>(), TimeProvider.System));
                builder.Services.AddScoped(provider => new WebsiteCertificateInspection(new(fixture.Directory, sessions, TimeProvider.System),
                    new WebsiteCertificatePublicReader(provider.GetRequiredService<PlatformDbContext>()), new(TimeProvider.System)));
            }
            if (orderProtection is not null && acme is not null)
            {
                builder.Services.AddScoped<IWebsiteAcmeOrders>(provider => new WebsiteAcmeOrders(
                    provider.GetRequiredService<PlatformDbContext>(), orderProtection, acme, TimeProvider.System,
                    new WebsiteCertificateKeyProtector(orderProtection)));
                builder.Services.AddScoped(provider => new WebsiteAcmeManagement(new(fixture.Directory, sessions, TimeProvider.System),
                    provider.GetRequiredService<IWebsiteAcmeOrders>(), new(enabled), fixture.Backend));
                if (gateway is not null)
                {
                    builder.Services.AddScoped<IWebsiteAcmeRenewalStore>(provider =>
                        (WebsiteAcmeOrders)provider.GetRequiredService<IWebsiteAcmeOrders>());
                    builder.Services.AddScoped(provider => new WebsiteAcmeRenewals(new(fixture.Directory, sessions, TimeProvider.System),
                        fixture.Directory, provider.GetRequiredService<IWebsiteAcmeRenewalStore>(),
                        provider.GetRequiredService<IWebsiteAcmeOrders>(), new(enabled), fixture.Backend, gateway, TimeProvider.System));
                    builder.Services.AddScoped(provider => new WebsiteAcmeIssuance(new(fixture.Directory, sessions, TimeProvider.System),
                        provider.GetRequiredService<IWebsiteAcmeOrders>(), new(enabled), fixture.Backend, gateway, acme));
                }
            }
            builder.Services.AddScoped<IWebsiteCertificateRevocationStore>(provider => provider.GetService<PlatformDbContext>() is { } context
                ? new WebsiteCertificateRevocationStore(context, TimeProvider.System) : new RejectUnexpectedRevocation());
            builder.Services.AddSingleton<IWebsiteCertificateCrlSource, WhaleDeck.Infrastructure.Sites.WebsiteCertificateCrlSource>();
            builder.Services.AddSingleton(provider => new WebsiteCrlPathCheck(new(TimeProvider.System), new(TimeProvider.System),
                provider.GetRequiredService<IWebsiteCertificateCrlSource>(), TimeProvider.System));
            fixture._app = builder.Build();
            fixture._app.UseExceptionHandler(error => error.Run(TraceAndErrors.WriteProblemAsync));
            fixture._app.UseAuthentication(); fixture._app.Use(SameOriginWriteProtection.InvokeAsync);
            fixture._app.UseAuthorization(); fixture._app.UseAntiforgery(); fixture._app.MapControllers();
            fixture._app.MapGet("/test/csrf", (HttpContext context, IAntiforgery csrf) => new CsrfToken(csrf.GetAndStoreTokens(context).RequestToken!));
            await fixture._app.StartAsync();
            return fixture;
        }
        // This controlled fixture creates tickets. It does not claim real Authentik login.
        public async Task<HttpClient> Client(string subject = "owner", bool administrator = true)
        {
            var address = new Uri(Assert.Single(_app.Urls)); var cookies = new CookieContainer();
            if (subject != "anonymous")
            {
                List<Claim> claims = [new("sub", subject), new(ClaimTypes.NameIdentifier, subject)];
                if (administrator) claims.Add(new("groups", "administrators"));
                var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")),
                    new() { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) }, "Cookies");
                var key = await _store.StoreAsync(ticket); LastLoginKey = key;
                var format = _app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies").TicketDataFormat;
                var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", key)], "Cookies")), new(), "Cookies");
                cookies.Add(address, new Cookie("whaledeck.session", format.Protect(reference), "/"));
            }
            return new(new SocketsHttpHandler { UseProxy = false, UseCookies = true, CookieContainer = cookies, AllowAutoRedirect = false })
                { BaseAddress = address };
        }
        public IServiceScopeFactory Scopes => _app.Services.GetRequiredService<IServiceScopeFactory>();
        public Task Logout() => _store.RemoveAsync(LastLoginKey!);
        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private sealed class Directory : IPrivilegedIdentityDirectory
    {
        public bool Administrator { get; set; } = true;
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken cancellationToken) =>
            Task.FromResult(new CurrentUserDto(subject, name, [], Administrator && subject is "owner" or "peer", DateTimeOffset.UtcNow.AddMinutes(5)));
    }
    private sealed record CsrfToken(string Value);
    private static async Task<string> Csrf(HttpClient client) => (await client.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Value;
    private static HttpRequestMessage Write(HttpClient client, HttpMethod method, string path, string csrf, HttpContent content, Guid? key = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-XSRF-TOKEN", csrf);
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        return request;
    }

    private sealed class RejectUnexpectedRevocation : IWebsiteCertificateRevocationStore
    {
        public Task RecordAsync(TerminalActor actor, WebsiteCertificatePublicMaterial material,
            Func<CancellationToken, Task> authorize, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected revocation for untrusted test chain.");
    }
}
