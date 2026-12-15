using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Api.Sites;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Worker;

[SupportedOSPlatform("linux")]
internal static class NativeWebsiteTlsHttpProbe
{
    private static readonly string[] Names = ["http-tls.example"];

    internal static async Task RunAsync(IServiceProvider workerProvider, RegisteredWebsiteRpcProbe rpc, WebsitePublicationPolicy policy,
        Guid siteId, string lab, MemoryBffSessionStorage sessions, Action<bool> setAdministrator, Action<bool> setUnavailable)
    {
        var applies = rpc.ApplyCalls; var stages = rpc.StageCalls;
        var protection = new EphemeralDataProtectionProvider();
        var keyProtector = new WebsiteCertificateKeyProtector(protection);
        var signer = new WebsitePublicationPlanProtector(protection);
        var sealer = new WebsiteCertificateRuntimeSealer(keyProtector, new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = rpc.CapabilityKeyFile }).Build());
        var store = new ServerSideTicketStore(sessions, protection, TimeProvider.System);
        var ticketFormat = new TicketDataFormat(protection.CreateProtector("native-tls-http-cookie"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication("Cookies").AddCookie(options =>
        {
            options.Cookie.Name = "whaledeck.session"; options.SessionStore = store; options.TicketDataFormat = ticketFormat;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorization(options => options.AddPolicy("Administrator", policy => policy.RequireAuthenticatedUser().RequireClaim("groups", "administrators")));
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-XSRF-TOKEN");
        builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute())).AddApplicationPart(typeof(WebsitesController).Assembly);
        builder.Services.AddSingleton<TerminalCookieIdentity>();
        builder.Services.AddDbContext<PlatformDbContext>(options => options.UseNpgsql(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_WORKER_CONNECTION"), pg => pg.EnableRetryOnFailure(3)));
        // Resolve the API's own gateway per the production registrations, including request disposal.
        builder.Configuration["Agent:SocketPath"] = rpc.SocketPath;
        builder.Configuration["Agent:CapabilityKeyFile"] = rpc.CapabilityKeyFile;
        builder.Configuration["Websites:Enabled"] = "true";
        builder.Services.AddSingleton<AgentGateway>();
        builder.Services.AddWebsiteManagement(builder.Configuration);
        builder.Services.AddSingleton(workerProvider.GetRequiredService<IPrivilegedIdentityDirectory>());
        builder.Services.AddSingleton(workerProvider.GetRequiredService<WebsiteAuthorization>());
        builder.Services.AddScoped(provider => new WebsiteManagement(new(true), provider.GetRequiredService<WebsiteAuthorization>(),
            new WebsiteDraftRepository(provider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector),
            new WebsitePublicationRepository(provider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector, sealer),
            new WebsitePublicationRepository(provider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector, sealer),
            new WebsitePublicationRepository(provider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector, sealer), signer, rpc.Gateway));
        builder.Services.AddScoped(provider => new WebsiteCertificateManagement(provider.GetRequiredService<WebsiteAuthorization>(),
            new WebsiteCertificateRepository(provider.GetRequiredService<PlatformDbContext>(), keyProtector, TimeProvider.System), keyProtector, TimeProvider.System));
        builder.Services.AddScoped(provider => new WebsiteCertificateInspection(provider.GetRequiredService<WebsiteAuthorization>(),
            new WebsiteCertificatePublicReader(provider.GetRequiredService<PlatformDbContext>()), new WebsiteCertificateChainCheck(TimeProvider.System)));
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddScoped<IWebsiteHomepageSource>(sp =>
            new WebsitePublicationRepository(sp.GetRequiredService<PlatformDbContext>(), TimeProvider.System));
        builder.Services.AddScoped<IWebsiteAvailabilityStore>(sp => new WebsiteAvailabilityStore(
            sp.GetRequiredService<PlatformDbContext>(), protection, sp.GetRequiredService<IWebsiteTrafficReader>(), TimeProvider.System));
        await using var app = builder.Build();
        app.UseExceptionHandler(error => error.Run(TraceAndErrors.WriteProblemAsync));
        app.UseAuthentication(); app.Use(SameOriginWriteProtection.InvokeAsync); app.UseAuthorization(); app.UseAntiforgery(); app.MapControllers();
        app.MapGet("/test/csrf", (HttpContext context, IAntiforgery antiforgery) => new CsrfToken(antiforgery.GetAndStoreTokens(context).RequestToken!));
        await app.StartAsync(); var address = new Uri(app.Urls.Single());
        using var anonymous = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = address };
        using (var denied = await anonymous.GetAsync("/api/v1/websites/runtime")) Require(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous HTTP cannot read runtime");
        const string expiryPath = "/api/v1/websites/certificates/expiry";
        using (var denied = await anonymous.GetAsync(expiryPath)) Require(denied.StatusCode == HttpStatusCode.Unauthorized, "expiry is private");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", "synthetic-worker-owner"), new Claim(ClaimTypes.NameIdentifier, "synthetic-worker-owner"), new Claim("groups", "administrators")], "Cookies")),
            new() { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) }, "Cookies");
        var login = await store.StoreAsync(ticket);
        var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", login)], "Cookies")), new(), "Cookies");
        var cookies = new CookieContainer(); cookies.Add(address, new Cookie("whaledeck.session", ticketFormat.Protect(reference), "/"));
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = true, CookieContainer = cookies, AllowAutoRedirect = false }) { BaseAddress = address };
        var csrf = (await client.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Value;
        rpc.OmitNextTlsCapability();
        using (var incomplete = await client.GetAsync("/api/v1/websites/runtime"))
            Require(incomplete.StatusCode == HttpStatusCode.ServiceUnavailable, "binding must not override a missing TLS capability");
        var capabilityCount = rpc.CapabilityCalls;
        var bindingCount = rpc.BindingCalls;
        rpc.DelayNextCapabilities();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var runtime = (await client.GetFromJsonAsync<WebsiteRuntimeView>("/api/v1/websites/runtime"))!;
        elapsed.Stop();
        Require(elapsed.ElapsedMilliseconds >= 5200 && rpc.CapabilityCalls == capabilityCount + 1 &&
            rpc.BindingCalls == bindingCount + 1, "one capability read and one binding after a slow reply");
        Require(runtime.SupportsHttpsRedirect && runtime.SupportsTransferLimits && runtime.SupportsHomepageCheck && runtime.SupportsTraffic && runtime.SupportsTls && runtime.Allocation.SequenceEqual(policy.Runtime.Allocation), "actual installed TLS capability reached HTTP");
        var certificateId = Guid.NewGuid();
        var certificate = await Call<WebsiteCertificateResult>(HttpMethod.Put, $"/api/v1/websites/certificates/{certificateId:D}/self-signed", Guid.NewGuid(),
            new { displayName = "HTTP TLS 测试", expectedVersion = 0, names = Names, algorithm = "EcdsaP256", days = 1 }, HttpStatusCode.OK);
        using (var checkedCertificate = await client.GetAsync($"/api/v1/websites/certificates/{certificateId:D}/inspection?expectedVersion=1"))
        {
            Require(checkedCertificate.StatusCode == HttpStatusCode.OK && checkedCertificate.Headers.CacheControl?.NoStore == true,
                "actual certificate inspection is available and uncached");
            var report = (await checkedCertificate.Content.ReadFromJsonAsync<WebsiteCertificateInspectionResult>())!;
            Require(report.CertificateId == certificateId && report.CertificateVersion == 1 &&
                report.Report.LeafSha256 == certificate.Certificate.Information.Sha256 &&
                !report.Report.SystemChainTrusted && !report.Report.NetworkChecksPerformed && !report.Report.HostnameChecked,
                "actual public inspection binds the saved self-signed version without claiming client trust");
        }
        var listeners = runtime.Allocation.Where(item => item.Address is "127.0.0.1" or "::1").ToArray();
        var previous = await Status();
        var limits = new WebsiteTransferLimits(1, 64);
        var change = new { transferLimits = limits, displayName = "实际 HTTP TLS", expectedVersion = previous.Draft.Version, listeners,
            hostnames = Names, isDefault = false,
            tls = new { certificateId, certificateVersion = certificate.Certificate.Version, listeners } };
        using (var bad = Request(HttpMethod.Put, $"/api/v1/websites/{siteId:D}/draft", Guid.NewGuid(), new
        { change.displayName, change.expectedVersion, change.listeners, change.hostnames, change.isDefault,
            tls = new { certificateId, certificateVersion = 1, listeners, privateKeyPem = "synthetic-refused" } }))
        using (var rejected = await client.SendAsync(bad)) Require(rejected.StatusCode == HttpStatusCode.BadRequest, "TLS body cannot carry a key");
        using (var missingCsrf = Request(HttpMethod.Put, $"/api/v1/websites/{siteId:D}/draft", Guid.NewGuid(), change))
        {
            missingCsrf.Headers.Remove("X-XSRF-TOKEN");
            using var rejected = await client.SendAsync(missingCsrf); Require(rejected.StatusCode == HttpStatusCode.BadRequest, "TLS write requires CSRF");
        }
        var draftPath = $"/api/v1/websites/{siteId:D}/draft";
        async Task RejectDraft(object body, HttpStatusCode expected)
        {
            using var request = Request(HttpMethod.Put, draftPath, Guid.NewGuid(), body);
            using var reply = await client.SendAsync(request);
            Require(reply.StatusCode == expected, "invalid routing settings rejected");
        }
        rpc.OmitNextTransferLimits();
        await RejectDraft(change, HttpStatusCode.Conflict);
        await RejectDraft(change with { transferLimits = new(-1, 64) }, HttpStatusCode.BadRequest);
        await RejectDraft(change with { transferLimits = new(1, 1048577) }, HttpStatusCode.BadRequest);
        await RejectDraft(new { change.displayName, change.expectedVersion, change.listeners, change.hostnames,
            change.isDefault, change.tls, transferLimits = new { maxConcurrentRequests = 2 } }, HttpStatusCode.BadRequest);
        setAdministrator(false);
        try { await RejectDraft(change, HttpStatusCode.Forbidden); }
        finally { setAdministrator(true); }
        Require((await Status()).Draft.Version == previous.Draft.Version, "rejected limits leave draft unchanged");
        var revokedId = Guid.NewGuid();
        _ = await Call<WebsiteCertificateResult>(HttpMethod.Put, $"/api/v1/websites/certificates/{revokedId:D}/self-signed", Guid.NewGuid(),
            new { displayName = "排队后撤销", expectedVersion = 0, names = Names, algorithm = "EcdsaP256", days = 1 }, HttpStatusCode.OK);
        var blockedDraft = await Call<WebsiteDraftWriteResult>(HttpMethod.Put, $"/api/v1/websites/{siteId:D}/draft", Guid.NewGuid(),
            change with { tls = change.tls with { certificateId = revokedId } }, HttpStatusCode.OK);
        Require(blockedDraft.Draft.Routing.TransferLimits == limits, "limits round-trip through the draft");
        await RejectDraft(new { change.displayName, expectedVersion = blockedDraft.Draft.Version, change.listeners,
            change.hostnames, change.isDefault, change.tls }, HttpStatusCode.Conflict);
        Require((await Status()).Draft.Routing.TransferLimits == limits, "older client cannot silently clear limits");
        var blockedPlan = await Plan("Publish");
        var blocked = await Confirm(blockedPlan);
        Require(blocked.State == "Queued", "confirmed before revocation");
        await using (var scope = workerProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var pending = await new WebsitePublicationWorkSource(db).NextAsync(default) ?? throw new InvalidOperationException();
            Require(pending.Id == blockedPlan.Id, "selected original queued job");
            var material = await new WebsiteCertificatePublicReader(db).ReadAsync(pending.Actor.Subject, revokedId, default);
            var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            await new WebsiteCertificateRevocationStore(db, TimeProvider.System).RecordAsync(pending.Actor, material!,
                ct => auth.RequireAdministratorAsync(pending.Actor, ct), default);
            var calls = 0;
            try
            {
                await new WebsitePublicationRepository(db, TimeProvider.System).StartTlsAsync(pending.Actor, pending.Id, pending.Version,
                    policy, async ct => { await auth.RequireAdministratorAsync(pending.Actor, ct); if (++calls == 2) throw new UnauthorizedAccessException(); }, default);
                throw new InvalidOperationException("Late denial did not roll back cancellation.");
            }
            catch (UnauthorizedAccessException) when (calls == 2) { }
            Require((await new WebsitePublicationWorkSource(db).NextAsync(default))?.Id == pending.Id, "late denial preserved queue");
        }
        using (var worker = Worker())
        {
            var tick = await worker.DispatchOnceAsync(default);
            Require(tick?.OperationId == blockedPlan.Id && tick.State == "Cancelled", "revoked queued job settled");
            Require(await worker.DispatchOnceAsync(default) is null, "cancelled work not retried");
        }
        var cancelled = await Confirm(blockedPlan);
        Require(cancelled.Replayed && cancelled.State == "Cancelled" && cancelled.ResultCode == "WEBSITE_CERTIFICATE_REVOKED",
            "confirmation replay returns the cancellation reason");
        await using (var scope = workerProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var job = await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == blockedPlan.Id);
            var intent = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == blockedPlan.Id);
            Require(job.State == "Cancelled" && job.AgentOperationId is null && job.StartedAtUtc is null &&
                intent.LeaseToken is null && intent.RootStartedAtUtc is null && intent.CompletedAtUtc is not null, "no dispatch lease");
            Require(await db.WebsitePublicationEvents.CountAsync(row => row.IntentId == blockedPlan.Id &&
                row.MessageCode == "WEBSITE_CERTIFICATE_REVOKED") == 1 &&
                await db.AuditEvents.CountAsync(row => row.JobId == blockedPlan.Id && row.Result == "Cancelled") == 1, "single cancellation event and audit");
            Require(await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM outbox_messages WHERE message_type='WebsitePublicationRequested' AND payload_json->>'jobId'={blockedPlan.Id.ToString("D")} AND processed_at_utc IS NOT NULL").SingleAsync() == 1, "outbox completed");
        }
        Require(!(await Status()).HostBusy && rpc.ApplyCalls == applies && rpc.StageCalls == stages, "host released without staging or applying");
        change = change with { expectedVersion = blockedDraft.Draft.Version };
        _ = await Call<WebsiteDraftWriteResult>(HttpMethod.Put, $"/api/v1/websites/{siteId:D}/draft", Guid.NewGuid(), change, HttpStatusCode.OK);
        var plan = await Plan("Publish"); Require(plan.Tls?.CertificateId == certificateId && plan.Tls.CertificateVersion == 1 && plan.Tls.Listeners.SequenceEqual(listeners), "HTTP approval exposes the frozen public TLS revision");
        Require(plan.TransferLimits == limits, "approval names the exact limits");
        rpc.OmitNextTransferLimits();
        using (var request = Request(HttpMethod.Post, $"/api/v1/websites/publication-plans/{plan.Id:D}/confirm", plan.Id,
            new { plan.Confirmation, confirmed = true }))
        using (var reply = await client.SendAsync(request))
            Require(reply.StatusCode == HttpStatusCode.Conflict, "unsupported Agent cannot approve limited site");
        Require(!(await Status()).HostBusy && rpc.ApplyCalls == applies && rpc.StageCalls == stages,
            "no queue or host call on missing transfer capability");
        var queued = await Confirm(plan);
        setAdministrator(false);
        try
        {
            using var refused = Worker();
            try { await refused.DispatchOnceAsync(default); throw new InvalidOperationException("Revoked HTTP owner reached Worker."); }
            catch (UnauthorizedAccessException) { }
        }
        finally { setAdministrator(true); }
        Require(rpc.ApplyCalls == applies && rpc.StageCalls == stages, "current authorization refused before TLS dispatch");
        await RunWorker(plan.Id);
        var generation = await Generation(plan.Id);
        await Https(SslProtocols.Tls12); await Https(SslProtocols.Tls13);
        var traffic = $"/api/v1/websites/{siteId:D}/traffic";
        using (var denied = await anonymous.GetAsync(traffic))
            Require(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous traffic rejected");
        using (var invalid = await client.GetAsync(traffic + "?hours=24&hours=6"))
            Require(invalid.StatusCode == HttpStatusCode.BadRequest, "duplicate filter rejected");
        using (var missing = await client.GetAsync($"/api/v1/websites/{Guid.NewGuid():D}/traffic"))
            Require(missing.StatusCode == HttpStatusCode.NotFound, "unknown site rejected");
        setAdministrator(false);
        try
        {
            using var denied = await client.GetAsync(traffic);
            Require(denied.StatusCode == HttpStatusCode.Forbidden, "revoked administrator traffic rejected");
        }
        finally { setAdministrator(true); }
        var baseline = await Read<WebsiteTrafficReport>(traffic);
        Require(baseline.Requests >= 2 && baseline.BodyBytes >= 2 * "synthetic-site-one\n".Length &&
            baseline.SiteId == siteId && baseline.ContainerLineLimit == 256 && baseline.Recent.Any(v => v.Status == 200),
            "actual HTTPS website access recorded");
        await Https(SslProtocols.Tls13, missing: true);
        var after = await Read<WebsiteTrafficReport>(traffic + "?hours=1");
        Require(after.Requests == baseline.Requests + 1 && after.ClientErrors == baseline.ClientErrors + 1 &&
            after.BodyBytes > baseline.BodyBytes && after.AverageMs >= 0, "one additional 404 counted with response bytes");
        var onlyErrors = await Read<WebsiteTrafficReport>(traffic + "?hours=1&statusClass=4");
        Require(onlyErrors.Requests == after.ClientErrors && onlyErrors.Recent.All(v => v.Status == 404) &&
            onlyErrors.Recent.Count > 0 && onlyErrors.ServerErrors == 0, "status filter applied to summary and details");
        var exact = await Read<WebsiteTrafficReport>(traffic + "?status=404");
        Require(exact.Status == 404 && exact.Requests == onlyErrors.Requests && exact.Recent.All(v => v.Status == 404),
            "exact 404 filter");
        using (var ambiguous = await client.GetAsync(traffic + "?status=404&statusClass=4"))
            Require(ambiguous.StatusCode == HttpStatusCode.BadRequest, "ambiguous filter rejected");
        var miss = exact.Recent.Single();
        var search = FormattableString.Invariant($"?status=404&minBodyBytes={miss.BodyBytes}&minDurationMs={miss.DurationMs}&order=slowest");
        var filtered = await Read<WebsiteTrafficReport>(traffic + search);
        Require(filtered.Recent.Single() == miss && filtered.Requests == 1 && filtered.P95Ms == miss.DurationMs &&
            filtered.MinBodyBytes == miss.BodyBytes && filtered.MinDurationMs == miss.DurationMs && filtered.Order == "slowest",
            "inclusive transfer and duration thresholds on actual 404");
        var noHits = await Read<WebsiteTrafficReport>(traffic + FormattableString.Invariant($"?status=404&minDurationMs={miss.DurationMs + 1}"));
        Require(noHits.Requests == 0 && noHits.P95Ms is null && noHits.Recent.Count == 0, "excluded faster request");
        var large = await Read<WebsiteTrafficReport>(traffic + "?minBodyBytes=1&order=largest");
        Require(large.Requests == after.Recent.Count(v => v.BodyBytes >= 1) && large.Order == "largest" &&
            large.Recent.SequenceEqual(after.Recent.Where(v => v.BodyBytes >= 1).OrderByDescending(v => v.BodyBytes)) &&
            large.Recent.Count == large.Requests && large.P95Ms.HasValue &&
            large.Recent.Count(v => v.DurationMs <= large.P95Ms) >= Math.Ceiling(0.95m * large.Requests) &&
            large.Recent.Count(v => v.DurationMs < large.P95Ms) < Math.Ceiling(0.95m * large.Requests), "response size ordering and percentile");
        var invalidQueries = new[] { "minDurationMs=-1", "minDurationMs=2147483648", "minBodyBytes=-1",
            "minBodyBytes=35184372088832", "order=count", "order=recent&order=largest", "minBodyBytes=0&minBodyBytes=1",
            "minDurationMs=", "url=example" };
        foreach (var query in invalidQueries)
        {
            using var invalidSearch = await client.GetAsync(traffic + "?" + query);
            Require(invalidSearch.StatusCode == HttpStatusCode.BadRequest, "invalid search rejected " + query);
        }
        var wire = await client.GetStringAsync(traffic);
        Require(!wire.Contains("traffic-marker", StringComparison.Ordinal) && !wire.Contains("http-tls.example", StringComparison.Ordinal)
            && !wire.Contains("127.0.0.1", StringComparison.Ordinal), "traffic report omitted URI, host and visitor address");
        Require(rpc.ApplyCalls == applies + 1 && rpc.StageCalls == stages + 1, "HTTP confirmed work physically applied exactly once");
        var homepage = $"/api/v1/websites/{siteId:D}/homepage-checks";
        var publishedVersion = (await Status()).PublishedVersion;
        var check = new { publishedVersion, listenerIndex = 0, hostnameIndex = 0 };
        async Task RefuseCheck(object input, HttpStatusCode expected, bool removeCsrf = false)
        {
            using var message = Request(HttpMethod.Post, homepage, Guid.NewGuid(), input);
            if (removeCsrf) message.Headers.Remove("X-XSRF-TOKEN");
            using var reply = await client.SendAsync(message);
            Require(reply.StatusCode == expected, "homepage check refusal " + (int)expected + " got " + (int)reply.StatusCode);
        }
        await RefuseCheck(check, HttpStatusCode.BadRequest, removeCsrf: true);
        await RefuseCheck(check with { publishedVersion = publishedVersion + 1 }, HttpStatusCode.Conflict);
        await RefuseCheck(check with { hostnameIndex = 1 }, HttpStatusCode.BadRequest);
        await RefuseCheck(new { publishedVersion, listenerIndex = 0, hostnameIndex = 0, url = "unsupported" }, HttpStatusCode.BadRequest);
        setAdministrator(false);
        try { await RefuseCheck(check, HttpStatusCode.Forbidden); }
        finally { setAdministrator(true); }
        async Task<int> Homepage()
        {
            var result = await Call<WebsiteHomepageReport>(HttpMethod.Post, homepage, Guid.NewGuid(), check, HttpStatusCode.OK);
            Require(result.SiteId == siteId && result.PublishedVersion == publishedVersion &&
                result.Observation is { Result: "Response", Tls: true, ElapsedMs: >= 0 }, "real TLS homepage probe");
            return result.Observation.Status!.Value;
        }
        Require(await Homepage() == 200, "published homepage healthy");
        var content = Path.Combine(lab, "registered, 网站 data", "sites", siteId.ToString("N"), "public");
        var index = Path.Combine(content, "index.html");
        Require(await File.ReadAllTextAsync(index) == "synthetic-site-one\n", "isolated synthetic homepage only");
        Require((await Status()).PublishedDraft?.Routing.TransferLimits == limits, "published limits persist");
        var transferMs = await CheckTransferAsync(content);
        var throttled = await Read<WebsiteTrafficReport>(traffic + "?status=429");
        Require(throttled.Requests == 1 && throttled.ClientErrors == 1, "concurrent refusal belongs to this site");
        var monitorPath = $"/api/v1/websites/{siteId:D}/availability";
        var enable = new { publishedVersion, revision = 0L, listenerIndex = 0, hostnameIndex = 0, enabled = true };
        async Task RejectMonitor(object input, HttpStatusCode expected, bool omitCsrf = false)
        {
            using var request = Request(HttpMethod.Put, monitorPath, Guid.NewGuid(), input);
            if (omitCsrf) request.Headers.Remove("X-XSRF-TOKEN");
            using var reply = await client.SendAsync(request);
            Require(reply.StatusCode == expected, "availability refused " + (int)expected + " got " + (int)reply.StatusCode);
        }
        async Task<WebsiteAvailabilityView> ChangeMonitor(long revision, bool enabled) =>
            await Call<WebsiteAvailabilityView>(HttpMethod.Put, monitorPath, Guid.NewGuid(), enable with { revision = revision, enabled = enabled }, HttpStatusCode.OK);
        Task<WebsiteAvailabilityView> Monitor() => Read<WebsiteAvailabilityView>(monitorPath);
        async Task DueNow()
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            Require(await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_availability_monitors SET due_at_utc=now() - interval '1 second' WHERE site_id={siteId} AND protected_grant IS NOT NULL") == 1,
                "advance only the isolated site's next check");
        }
        async Task<bool> Tick()
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<WebsiteAvailability>().ProcessNextAsync(default);
        }
        Require((await Monitor()).State == "Disabled", "no automatic checks by default");
        await RejectMonitor(enable, HttpStatusCode.BadRequest, true);
        await RejectMonitor(enable with { publishedVersion = publishedVersion + 1 }, HttpStatusCode.Conflict);
        await RejectMonitor(enable with { hostnameIndex = 31 }, HttpStatusCode.BadRequest);
        await RejectMonitor(new { publishedVersion, revision = 0, listenerIndex = 0, hostnameIndex = 0, enabled = true, url = "unsupported" },
            HttpStatusCode.BadRequest);
        setAdministrator(false);
        try { await RejectMonitor(enable, HttpStatusCode.Forbidden); }
        finally { setAdministrator(true); }
        Require(await ChangeMonitor(0, true) is { State: "Pending", Revision: 1 }, "explicit opt-in");
        await RejectMonitor(enable, HttpStatusCode.Conflict);
        await RejectMonitor(enable with { enabled = false, revision = 1L, listenerIndex = 15 }, HttpStatusCode.Conflict);
        using (var scheduler = new WebsiteAvailabilityBackgroundService(app.Services.GetRequiredService<IServiceScopeFactory>(),
            new(true), NullLogger<WebsiteAvailabilityBackgroundService>.Instance))
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await scheduler.StartAsync(wait.Token);
            try
            {
                while ((await Monitor()).State == "Pending") await Task.Delay(250, wait.Token);
                Require(await Monitor() is { State: "Up", LastStatus: 200, ConsecutiveFailures: 0 },
                    "actual background service scheduled TLS check");
            }
            finally { await scheduler.StopAsync(default); }
        }
        Require(!await Tick(), "next tick not due");
        await DueNow();
        setUnavailable(true);
        try { Require(await Tick(), "temporary identity outage processed"); }
        finally { setUnavailable(false); }
        Require(await Monitor() is { State: "Up", Revision: 1, ConsecutiveFailures: 1, LastResult: "CheckFailed",
            LastStatus: null, IssueCode: "IdentityUnavailable", PausedAtUtc: null, DueAtUtc: not null },
            "failed identity lookup is visible without revoking the schedule");
        await DueNow();
        Require(await Tick() && await Monitor() is { State: "Up", Revision: 1, LastStatus: 200,
            ConsecutiveFailures: 0, IssueCode: null, PausedAtUtc: null }, "next authorized check clears prior failure");
        var held = Path.Combine(lab, "synthetic-homepage.held");
        File.Move(index, held);
        int missingStatus;
        try
        {
            missingStatus = await Homepage();
            Require(missingStatus is 403 or 404, "published site missing its homepage was detected");
            for (var i = 1; i <= 3; i++)
            {
                await DueNow();
                Require(await Tick(), "missing homepage scheduled check ran");
                var view = await Monitor();
                Require(view.LastStatus == missingStatus && view.ConsecutiveFailures == Math.Min(i, 2) &&
                    view.State == (i == 1 ? "Up" : "Down"), "failure threshold and persistent state");
                await using var scope = app.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                Require(await db.NotificationEvents.CountAsync(x => x.SourceKind == "Website" && x.SourceId == siteId) ==
                    (i == 1 ? 0 : 1), "one notice for the incident");
            }
        }
        finally { File.Move(held, index); }
        Require(await Homepage() == 200 && rpc.ApplyCalls == applies + 1 && rpc.StageCalls == stages + 1,
            "restored file available without republishing");
        await DueNow();
        Require(await Tick() && await Monitor() is { State: "Up", LastStatus: 200, ConsecutiveFailures: 0 }, "automatic recovery");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var inbox = new NotificationRepository(db);
            var owner = new WhaleDeck.Application.Models.NotificationContext("synthetic-worker-owner", true, "monitor");
            var query = new WhaleDeck.Application.Models.NotificationQuery(Kind: "Website");
            var notices = (await inbox.ListAsync(owner, query, default)).Items.ToArray();
            Require(notices.Length == 2 && notices[0].MessageCode == "WEBSITE_CHECK_RECOVERED" && notices[1].MessageCode == "WEBSITE_CHECK_DOWN"
                && notices.All(item => item.SourceId == siteId && item.TargetPath == $"/websites?siteId={siteId:D}"), "owner incident and recovery");
            Require((await inbox.ListAsync(owner with { Subject = "other" }, query, default)).Items.Count == 0 &&
                (await inbox.ListAsync(owner with { IsAdministrator = false }, query, default)).Items.Count == 0, "no other inbox exposure");
            try
            {
                await inbox.SetReadAsync(owner with { IsAdministrator = false }, notices[0].Id, true, default);
                throw new InvalidOperationException("revoked reader marked a private website notice");
            }
            catch (KeyNotFoundException) { }
            await inbox.SetReadAsync(owner, notices[0].Id, true, default);
            await DueNow();
            var monitors = scope.ServiceProvider.GetRequiredService<IWebsiteAvailabilityStore>();
            var expired = await monitors.ClaimAsync(default);
            Require(expired is not null && !await Tick(), "active claim excludes a second reader");
            Require(await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_availability_monitors SET lease_until_utc=now()-interval '1 second' WHERE site_id={siteId}") == 1,
                "advance one abandoned lease");
            Require(await Tick() && !await monitors.CurrentAsync(expired!, default), "a fresh scope takes over after expiry");
            await monitors.FinishAsync(expired!, null, "Timeout", null, default);
            Require(await Monitor() is { LastStatus: 200, ConsecutiveFailures: 0 }, "expired owner cannot overwrite a later result");
            await DueNow();
            var old = await monitors.ClaimAsync(default);
            Require(old is not null && !await Tick(), "overlapping poll suppressed");
            Require(await ChangeMonitor(1, false) is { State: "Disabled", Revision: 2 }, "stop during in-flight check");
            await monitors.FinishAsync(old!, null, "Timeout", null, default);
            Require(!await Tick() && await Monitor() is { State: "Disabled", CheckedAtUtc: null }, "late result ignored");
        }
        _ = await ChangeMonitor(2, true);
        setAdministrator(false);
        try { Require(await Tick(), "revoked owner processed"); }
        finally { setAdministrator(true); }
        var paused = await Monitor();
        Require(paused is { State: "Paused", Revision: 4, DueAtUtc: null, IssueCode: "AdministratorRequired",
            PausedAtUtc: not null, LastResult: null, CheckedAtUtc: null }, "revocation removes future approval");
        Require(!await Tick() && await Monitor() == paused, "new requests preserve the original reason and timestamp");
        Require(await ChangeMonitor(4, true) is { State: "Pending", IssueCode: null, PausedAtUtc: null },
            "explicit approval clears the previous interruption");
        var monitorWire = await client.GetStringAsync(monitorPath);
        Require(!monitorWire.Contains("grant", StringComparison.OrdinalIgnoreCase) &&
            !monitorWire.Contains("binding", StringComparison.OrdinalIgnoreCase), "no approval in wire response");
        var replay = await Confirm(plan); Require(replay.Replayed, "HTTP confirmation replay resolved original operation");
        using (var idle = Worker()) Require(await idle.DispatchOnceAsync(default) is null, "HTTP replay did not execute again");
        using (var response = await client.GetAsync(expiryPath))
        {
            Require(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true, "expiry is not cached");
            var report = (await response.Content.ReadFromJsonAsync<WebsiteExpiryReport>())!;
            var due = report.Items.Single(row => row.CertificateId == certificateId);
            Require(due.IsCurrent && due.Version == 1 && due.Stage == "Day" && due.PublishedSites.Single().SiteId == siteId &&
                due.NotAfterUtc == certificate.Certificate.Information.NotAfterUtc, "one combined current and published alert");
        }
        var renewed = await Call<WebsiteCertificateResult>(HttpMethod.Put, $"/api/v1/websites/certificates/{certificateId:D}/self-signed", Guid.NewGuid(),
            new { displayName = "长期新证书", expectedVersion = 1, names = Names, algorithm = "EcdsaP256", days = 90 }, HttpStatusCode.OK);
        var older = (await Read<WebsiteExpiryReport>(expiryPath)).Items.Single(row => row.CertificateId == certificateId);
        Require(!older.IsCurrent && older.Version == 1 && older.PublishedSites.Single().SiteId == siteId, "old published version still expires");
        await Https(SslProtocols.Tls12);
        using (var expiry = new WebsiteExpiryWorker(workerProvider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<WebsiteExpiryWorker>.Instance))
        {
            Require(await expiry.CheckOnceAsync(default) > 0 && await expiry.CheckOnceAsync(default) == 0, "durable notification deduplication");
        }
        await using (var scope = workerProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var inbox = new NotificationRepository(db);
            var owner = new WhaleDeck.Application.Models.NotificationContext("synthetic-worker-owner", true, "expiry");
            var query = new WhaleDeck.Application.Models.NotificationQuery(Kind: "Certificate");
            var notice = (await inbox.ListAsync(owner, query, default)).Items.Single(row => row.SourceId == certificateId);
            Require(notice.MessageCode == "WEBSITE_EXPIRY_DAY" && notice.TargetPath == "/websites" &&
                notice.Title.Contains("24", StringComparison.Ordinal), "specific expiry message");
            Require((await inbox.ListAsync(owner with { IsAdministrator = false }, query, default)).Items.Count == 0 &&
                (await inbox.ListAsync(owner with { Subject = "other" }, query, default)).Items.Count == 0, "expiry requires owner and administrator");
            Require((await new WebsiteExpiryReader(db).ReadAsync("other", DateTimeOffset.UtcNow, default)).Items.Count == 0, "owner only");
            Require(await db.NotificationEvents.CountAsync(row => row.SourceKind == "Certificate" && row.SourceId == certificateId &&
                row.Audience == "Subject" && row.RecipientSubject == owner.Subject) == 1, "one private notification");
        }
        var stop = await Plan("Unpublish"); _ = await Confirm(stop); await RunWorker(stop.Id);
        Require((await Status()).PublishedDraft is null && rpc.ApplyCalls == applies + 2 && rpc.StageCalls == stages + 1, "HTTP stop released site without key delivery");
        Require(!(await Read<WebsiteExpiryReport>(expiryPath)).Items.Any(row => row.CertificateId == certificateId), "stop clears retired version");
        await RefuseCheck(check, HttpStatusCode.NotFound);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            Require(!await db.Set<WhaleDeck.Domain.Entities.WebsiteAvailabilityMonitor>().AnyAsync(x => x.SiteId == siteId)
                && !await Tick(), "unpublish clears automatic checks");
        }
        using (var stopped = await client.GetAsync(traffic))
            Require(stopped.StatusCode == HttpStatusCode.NotFound, "stopped site traffic no longer exposed");
        var stoppedDraft = (await Status()).Draft;
        Require(stoppedDraft.Routing.TransferLimits == limits && stop.TransferLimits == limits, "stop preserves draft limits");
        var destination = listeners.Single(x => x.Address == "127.0.0.1");
        var plain = runtime.Allocation.Single(x => x.Address == "127.0.0.2" && x.Port != destination.Port);
        var redirect = new WebsiteHttpsRedirect(Names[0], destination.Port, 308);
        var redirectChange = new
        {
            change.displayName, expectedVersion = stoppedDraft.Version, listeners = new[] { plain, destination },
            change.hostnames, change.isDefault, transferLimits = limits, httpsRedirect = redirect,
            tls = new { certificateId, certificateVersion = renewed.Certificate.Version, listeners = new[] { destination } }
        };
        rpc.OmitNextRedirect();
        await RejectDraft(redirectChange, HttpStatusCode.Conflict);
        await RejectDraft(redirectChange with { httpsRedirect = redirect with { Hostname = "other.example" } }, HttpStatusCode.BadRequest);
        await RejectDraft(redirectChange with { httpsRedirect = redirect with { Port = plain.Port } }, HttpStatusCode.BadRequest);
        await RejectDraft(redirectChange with { httpsRedirect = redirect with { StatusCode = 200 } }, HttpStatusCode.BadRequest);
        var savedRedirect = await Call<WebsiteDraftWriteResult>(HttpMethod.Put, draftPath, Guid.NewGuid(), redirectChange, HttpStatusCode.OK);
        Require(savedRedirect.Draft.Routing.HttpsRedirect == redirect, "redirect persisted");
        await RejectDraft(new { change.displayName, expectedVersion = savedRedirect.Draft.Version, redirectChange.listeners,
            change.hostnames, change.isDefault, transferLimits = limits, redirectChange.tls }, HttpStatusCode.Conflict);
        var redirectPlan = await Plan("Publish");
        Require(redirectPlan.HttpsRedirect == redirect, "approved redirect matches draft");
        _ = await Confirm(redirectPlan);
        await RunWorker(redirectPlan.Id);
        Require((await Status()).PublishedDraft?.Routing.HttpsRedirect == redirect, "redirect published");
        using var plainClient = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(10) };
        async Task<int> VerifyHttp(string host, string path, HttpStatusCode status)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{plain.Address}:{plain.Port}{path}");
            request.Headers.Host = host;
            request.Headers.ConnectionClose = true;
            using var reply = await plainClient.SendAsync(request);
            Require(reply.StatusCode == status, "HTTP status at redirect listener");
            var expected = status is HttpStatusCode.PermanentRedirect or HttpStatusCode.TemporaryRedirect
                ? $"https://{Names[0]}:{destination.Port}{path}" : null;
            Require(reply.Headers.Location?.OriginalString == expected, "fixed public authority, path and query");
            if (status == HttpStatusCode.OK)
                Require(await reply.Content.ReadAsStringAsync() == "synthetic-site-one\n", "HTTP files restored after redirect removal");
            return (int)reply.StatusCode;
        }
        const string pathWithQuery = "/docs/a%20b?x=1&y=2";
        var permanent = await VerifyHttp(Names[0], "/", HttpStatusCode.PermanentRedirect);
        await VerifyHttp(Names[0] + ":1234", pathWithQuery, HttpStatusCode.PermanentRedirect);
        await VerifyHttp("other.example", "/", HttpStatusCode.NotFound);
        await VerifyHttp(Names[0], "/.hidden", HttpStatusCode.NotFound);
        certificate = renewed;
        using (var secure = CreateTlsClient(SslProtocols.Tls13))
        using (var page = await secure.GetAsync($"https://{Names[0]}:{destination.Port}/"))
            Require(page.StatusCode == HttpStatusCode.OK && page.Headers.Location is null, "TLS endpoint serves content without redirect loop");
        var stopRedirect = await Plan("Unpublish");
        Require(stopRedirect.HttpsRedirect == redirect, "stop identifies the active redirect");
        _ = await Confirm(stopRedirect);
        await RunWorker(stopRedirect.Id);
        Require((await Status()).PublishedDraft is null && rpc.ApplyCalls == applies + 4 && rpc.StageCalls == stages + 2,
            "redirect unpublish released listeners");
        async Task<WebsiteDraftWriteResult> PublishRule(long version, WebsiteHttpsRedirect rule)
        {
            var updated = await Call<WebsiteDraftWriteResult>(HttpMethod.Put, draftPath, Guid.NewGuid(),
                redirectChange with { expectedVersion = version, httpsRedirect = rule }, HttpStatusCode.OK);
            Require(updated.Draft.Routing.HttpsRedirect == rule, "redirect revision saved");
            var preview = await Plan("Publish");
            Require(preview.HttpsRedirect == rule, "redirect revision approved");
            _ = await Confirm(preview);
            await RunWorker(preview.Id);
            Require((await Status()).PublishedDraft?.Routing.HttpsRedirect == rule, "redirect revision published");
            return updated;
        }
        var temporaryDraft = await PublishRule(savedRedirect.Draft.Version, redirect with { StatusCode = 307 });
        var temporary = await VerifyHttp(Names[0], "/", HttpStatusCode.TemporaryRedirect);
        await VerifyHttp(Names[0] + ":1234", pathWithQuery, HttpStatusCode.TemporaryRedirect);
        var reset = new WebsiteHttpsRedirect("", 0, 0);
        var restoredDraft = await PublishRule(temporaryDraft.Draft.Version, reset);
        var plainRestored = await VerifyHttp(Names[0], "/", HttpStatusCode.OK);
        await VerifyHttp(Names[0], pathWithQuery, HttpStatusCode.NotFound);
        using (var tlsAfterReset = CreateTlsClient(SslProtocols.Tls12))
        using (var page = await tlsAfterReset.GetAsync($"https://{Names[0]}:{destination.Port}/"))
            Require(page.StatusCode == HttpStatusCode.OK && page.Headers.Location is null, "clearing redirect retains HTTPS");
        var stopRestored = await Plan("Unpublish");
        Require(stopRestored.HttpsRedirect == reset, "stop identifies cleared rule");
        _ = await Confirm(stopRestored);
        await RunWorker(stopRestored.Id);
        Require((await Status()).PublishedDraft is null && rpc.ApplyCalls == applies + 7 && rpc.StageCalls == stages + 4,
            "temporary redirect and plain HTTP replacement both applied");
        var cleared = await Call<WebsiteDraftWriteResult>(HttpMethod.Put, draftPath, Guid.NewGuid(),
            new { change.displayName, expectedVersion = restoredDraft.Draft.Version, change.listeners, change.hostnames,
                change.isDefault, transferLimits = new WebsiteTransferLimits(0, 0), httpsRedirect = reset }, HttpStatusCode.OK);
        Require((await Status()).Draft.Routing.HttpsRedirect == new WebsiteHttpsRedirect("", 0, 0), "explicit redirect removal persists");
        Require(cleared.Draft.Routing.TransferLimits == new WebsiteTransferLimits(0, 0) &&
            (await Status()).Draft.Routing.TransferLimits == cleared.Draft.Routing.TransferLimits, "explicit limit removal persists");
        await store.RemoveAsync(login);
        using (var loggedOut = await client.GetAsync($"/api/v1/websites/{siteId:D}")) Require(loggedOut.StatusCode == HttpStatusCode.Unauthorized, "actual opaque session removed");
        await app.StopAsync();
        File.WriteAllText(Path.Combine(lab, "tls-http-scenarios.json"), JsonSerializer.Serialize(new {
            httpsRedirect = new { forwarded = 4, missing = 3, encrypted = 200, status = permanent, temporary, plainRestored,
                preservedQuery = true, fixedPort = true, unsupportedAgentRefused = true, previousClientRefused = true, cleared = true },
            transfer = new { transferMs, bodyBytes = 262144, concurrentStatus = 429, restoredStatus = 200,
                limits.MaxConcurrentRequests, limits.DownloadKiBPerSecond, oldClientRefused = true, unauthorizedRefused = true, cleared = true, crossListener = true, unsupportedAgentRefused = true },
            passed = true, expiryTracksPublishedVersionAndOwnerInbox = true, queuedRevocationCancelledBeforeStageAndReplacementPublished = true, actualHttpCookieCsrfSqlWorkerPrivateRpcNginxSql = true, apiPrivateProtectorAbsentFromWorker = true,
            runtimeRead = new { capabilityReads = 1, bindingReads = 1, slowReplyMs = elapsed.ElapsedMilliseconds, missingTlsRefused = true },
            homepage = new { healthy = 200, missingStatus, restored = 200, tls = true, stoppedRefused = true },
            availability = new { threshold = 2, missingStatus, missingChecks = 3, incidents = 1, recoveries = 1,
                ownerOnly = true, lateIgnored = true, revocationPaused = true,
                pauseReasonPersisted = true, identityOutageRetried = true, approvalClearsReason = true, unpublishCleared = true, hostedCheck = true, expiredLeaseReclaimed = true },
            siteTraffic = new { baseline.Requests, baseline.BodyBytes, after404 = after.Requests, filtered = onlyErrors.Requests, exact404 = exact.Requests,
                redacted = true, stoppedRefused = true, actualSqlRpcDockerLogs = true,
                search = new { miss.BodyBytes, filtered.P95Ms, invalid = invalidQueries.Length, large.Requests, excluded = noHits.Requests } },
            publicRevisionOnlyInHttp = true, actualTls12AndTls13 = 6, physicalApplyCalls = rpc.ApplyCalls - applies, physicalStageCalls = rpc.StageCalls - stages,
            originalConfirmReplayNoWork = true, currentAdministratorRefusedBeforeRoot = true, anonymousCsrfPrivateKeyAndLogoutRefused = true,
            controlledCookieAndIdentityNotAuthentikLogin = true, noBrowserOrInstalledReleaseAccepted = true }));

        WebsitePublicationWorker Worker() => new(workerProvider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebsitePublicationWorker>.Instance);
        Task<WebsitePublicationStatus> Status() => Read<WebsitePublicationStatus>($"/api/v1/websites/{siteId:D}");
        async Task<T> Read<T>(string path) => (await client.GetFromJsonAsync<T>(path))!;
        HttpRequestMessage Request(HttpMethod method, string path, Guid key, object body)
        {
            var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Origin", address.GetLeftPart(UriPartial.Authority)); request.Headers.Add("X-XSRF-TOKEN", csrf);
            request.Headers.Add("Idempotency-Key", key.ToString("D")); return request;
        }
        async Task<T> Call<T>(HttpMethod method, string path, Guid key, object body, HttpStatusCode expected)
        {
            using var request = Request(method, path, key, body); using var response = await client.SendAsync(request);
            Require(response.StatusCode == expected, "actual HTTP status for " + path + ": " + (int)response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Require(!text.Contains("privateKey", StringComparison.OrdinalIgnoreCase) && !text.Contains("ciphertext", StringComparison.OrdinalIgnoreCase) && !text.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal), "HTTP response has only public metadata");
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        async Task<WebsitePublicationPlanView> Plan(string action)
        {
            var status = await Status(); return await Call<WebsitePublicationPlanView>(HttpMethod.Post, $"/api/v1/websites/{siteId:D}/publication-plans", Guid.NewGuid(),
                new { draftVersion = status.Draft.Version, publishedVersion = status.PublishedVersion, hostVersion = status.HostVersion, action }, HttpStatusCode.OK);
        }
        Task<WebsitePublicationView> Confirm(WebsitePublicationPlanView value) => Call<WebsitePublicationView>(HttpMethod.Post, $"/api/v1/websites/publication-plans/{value.Id:D}/confirm", value.Id,
            new { confirmation = value.Confirmation, confirmed = true }, HttpStatusCode.Accepted);
        async Task RunWorker(Guid id)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)); using var worker = Worker(); await worker.StartAsync(default);
            while (true)
            {
                await using var scope = workerProvider.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().WebsitePublicationIntents.AsNoTracking().AnyAsync(row => row.Id == id && row.State == "Applied", timeout.Token)) break;
                await Task.Delay(100, timeout.Token);
            }
            await worker.StopAsync(default);
        }
        async Task<string> Generation(Guid id)
        { await using var scope = workerProvider.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == id)).TargetGeneration; }
        HttpClient CreateTlsClient(SslProtocols protocol, bool ipv6 = false)
        {
            var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            handler.ConnectCallback = async (_, token) => {
                var endpoint = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
                var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(endpoint, listeners.Single(item => item.Address == endpoint.ToString()).Port, token); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            };
            handler.SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = protocol,
                CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
                RemoteCertificateValidationCallback = (_, cert, _, errors) => cert is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                    cert.GetCertHashString(HashAlgorithmName.SHA256).Equals(certificate.Certificate.Information.Sha256, StringComparison.OrdinalIgnoreCase) };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        }
        async Task<long> CheckTransferAsync(string directory)
        {
            var path = Path.Combine(directory, "transfer.bin");
            var bytes = RandomNumberGenerator.GetBytes(256 * 1024);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await file.WriteAsync(bytes);
            try
            {
                File.SetUnixFileMode(path, File.GetUnixFileMode(Path.Combine(directory, "index.html")));
                using var download = CreateTlsClient(SslProtocols.Tls13);
                using var second = CreateTlsClient(SslProtocols.Tls12, ipv6: true);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var timer = System.Diagnostics.Stopwatch.StartNew();
                using var first = await download.GetAsync("https://http-tls.example/transfer.bin",
                    HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                Require(first.StatusCode == HttpStatusCode.OK && first.Content.Headers.ContentLength == bytes.Length, "started real TLS transfer");
                using var overflow = await second.GetAsync("https://http-tls.example/", deadline.Token);
                Require(overflow.StatusCode == HttpStatusCode.TooManyRequests, "second active request refused");
                var actual = await first.Content.ReadAsByteArrayAsync(deadline.Token);
                timer.Stop();
                Require(actual.AsSpan().SequenceEqual(bytes) && timer.ElapsedMilliseconds >= 2500, "download paced and complete");
                using var resumed = await second.GetAsync("https://http-tls.example/", deadline.Token);
                Require(resumed.StatusCode == HttpStatusCode.OK, "slot released after download");
                return timer.ElapsedMilliseconds;
            }
            finally { File.Delete(path); }
        }
        async Task Https(SslProtocols protocol, bool missing = false)
        {
            using var httpsClient = CreateTlsClient(protocol);
            if (missing)
            {
                using var missingPage = await httpsClient.GetAsync("https://http-tls.example/missing-traffic-marker?traffic-marker=1");
                Require(missingPage.StatusCode == HttpStatusCode.NotFound, "real TLS 404");
                return;
            }
            using var response = await httpsClient.GetAsync("https://http-tls.example/");
            Require(response.StatusCode == HttpStatusCode.OK && response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == generation &&
                (await response.Content.ReadAsStringAsync()).Contains("synthetic-site-one", StringComparison.Ordinal), "HTTP approval reached actual pinned TLS content and generation");
        }
    }
    private sealed record CsrfToken(string Value);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException("Native TLS HTTP proof failed: " + message); }
}
