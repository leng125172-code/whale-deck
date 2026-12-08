using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Security;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Infrastructure.Security;

namespace WhaleDeck.IntegrationTests.Api;

public sealed class ReleaseAuditHttpTests
{
    private const string Route = "/api/v1/security/release-audits";
    private const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private static readonly string[] ExampleFixVersions = ["2.0"];
    private static readonly DateTimeOffset ExampleScanTime = new(2026, 12, 8, 6, 22, 43, TimeSpan.Zero);
    private static readonly string ExamplePolicySha256 = new('a', 64);

    [Fact]
    public async Task AdministratorCanReadAndDownloadPublishedReportWithAudit()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temporary = new TemporaryCatalog();
        var fixture = Environment.GetEnvironmentVariable("WHALEDECK_TEST_RELEASE_AUDIT_ZIP");
        var archive = fixture is not null ? await File.ReadAllBytesAsync(fixture) : CreateArchive();
        var digest = Convert.ToHexStringLower(SHA256.HashData(archive));
        temporary.Publish(digest, archive);
        var audit = new RecordedDownloads();
        var connection = Environment.GetEnvironmentVariable("WHALEDECK_TEST_RELEASE_AUDIT_DB");
        if (connection is not null)
        {
            var configured = new NpgsqlConnectionStringBuilder(connection);
            if (configured.Host != "127.0.0.1" || configured.Database is null ||
                !Regex.IsMatch(configured.Database, "^wdv_release_audit_[a-f0-9]{16}$"))
                throw new InvalidOperationException("The audit HTTP test requires an isolated loopback database.");
        }
        var identity = new DirectoryIdentity();
        var protection = new EphemeralDataProtectionProvider();
        var tickets = new TicketDataFormat(protection.CreateProtector("release-audit-http"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<IReleaseAuditCatalog>(temporary.Catalog);
        if (connection is null)
            builder.Services.AddSingleton<IReleaseAuditReadAudit>(audit);
        else
        {
            builder.Services.AddDbContext<PlatformDbContext>(options => options.UseNpgsql(connection));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddScoped<IReleaseAuditReadAudit, ReleaseAuditReadAudit>();
            builder.Services.AddScoped<IJobRepository, JobRepository>();
            builder.Services.AddScoped<OperationService>();
        }
        builder.Services.AddSingleton<IIdentityDirectory>(identity);
        builder.Services.AddScoped<IAuthorizationHandler, AdministratorAuthorizationHandler>();
        builder.Services.AddAuthentication(CookieScheme).AddCookie(options =>
        {
            options.Cookie.Name = "release-audit-test-session";
            options.TicketDataFormat = tickets;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorization(options => options.AddPolicy("Administrator",
            policy => policy.RequireAuthenticatedUser().AddRequirements(new AdministratorRequirement())));
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-XSRF-TOKEN");
        builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
            .AddApplicationPart(typeof(ReleaseAuditsController).Assembly);
        await using var app = builder.Build();
        app.UseExceptionHandler(error => error.Run(TraceAndErrors.WriteProblemAsync));
        app.UseAuthentication();
        app.Use(SameOriginWriteProtection.InvokeAsync);
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapGet("/test/csrf", (IAntiforgery antiforgery, Microsoft.AspNetCore.Http.HttpContext context) =>
            antiforgery.GetAndStoreTokens(context).RequestToken).RequireAuthorization();
        app.MapControllers();
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetService<PlatformDbContext>();
        if (database is not null) await database.Database.MigrateAsync();
        await app.StartAsync();
        var server = new Uri(Assert.Single(app.Urls));
        using var anonymous = new HttpClient { BaseAddress = server };
        using var member = Client(server, tickets, "member");
        using var admin = Client(server, tickets, "administrator");
        var download = $"{Route}/{digest}/download";

        using (var response = await anonymous.GetAsync(download))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await member.GetAsync(download))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var crossSite = new HttpRequestMessage(HttpMethod.Get, download))
        {
            crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
            using var response = await admin.SendAsync(crossSite);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.Empty(audit.Events);
        if (database is not null) Assert.False(await database.AuditEvents.AnyAsync());

        var reports = await admin.GetFromJsonAsync<ReleaseAuditList>(Route);
        Assert.Equal(digest, Assert.Single(Assert.IsType<ReleaseAuditList>(reports).Reports).ReportSha256);
        var detail = await admin.GetFromJsonAsync<ReleaseAuditDetail>($"{Route}/{digest}");
        Assert.Equal(digest, Assert.IsType<ReleaseAuditDetail>(detail).Report.ReportSha256);
        if (fixture is null)
        {
            Assert.Equal(new ReleaseAuditFindings(ExampleScanTime, 1, 1, 0, 1), detail.Findings);
            Assert.Equal(ExamplePolicySha256, detail.Report.ExceptionPolicySha256);
        }
        else
            Assert.True(detail.Findings is { Matches: > 0 });

        using (var response = await admin.GetAsync(download))
        {
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(digest, Assert.Single(response.Headers.GetValues("X-Content-SHA256")));
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(archive, await response.Content.ReadAsByteArrayAsync());
        }
        if (database is null)
        {
            var recorded = Assert.Single(audit.Events);
            Assert.Equal(("administrator", digest, archive.LongLength), recorded);
        }
        else
        {
            var recorded = await database.AuditEvents.AsNoTracking().SingleAsync();
            Assert.Equal("administrator", recorded.ActorSubject);
            Assert.Equal("security.release-audit.download", recorded.Action);
            Assert.Equal("Prepared", recorded.Result);
            Assert.Equal(digest, recorded.TargetId);
            Assert.False(string.IsNullOrWhiteSpace(recorded.TraceId));
            using var json = JsonDocument.Parse(Assert.IsType<string>(recorded.DetailJson));
            Assert.Equal(archive.LongLength, json.RootElement.GetProperty("sizeBytes").GetInt64());
            Assert.Equal(detail.Report.ReleaseSha256, json.RootElement.GetProperty("releaseSha256").GetString());
            Assert.Equal(detail.Report.ExceptionPolicySha256, json.RootElement.GetProperty("exceptionPolicySha256").GetString());
            var job = await VerifyScanSubmissionAsync(database, server, member, admin, detail.Report.ReleaseSha256);
            await VerifyScanDispatchAsync(database, identity, job, detail.Report.ReleaseSha256, digest);
        }
        identity.Revoked = true;
        using (var response = await admin.GetAsync(download))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        if (database is null) Assert.Single(audit.Events);
        else Assert.Equal(6, await database.AuditEvents.CountAsync());
    }

    private static async Task<JobDto> VerifyScanSubmissionAsync(
        PlatformDbContext database, Uri server, HttpClient member, HttpClient admin, string digest)
    {
        var key = Guid.NewGuid().ToString("N");
        var token = await admin.GetStringAsync("/test/csrf");
        var origin = server.GetLeftPart(UriPartial.Authority);

        async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string value, string site, string? csrf)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Route}/scans")
            {
                Content = JsonContent.Create(new { releaseSha256 = value, idempotencyKey = key })
            };
            request.Headers.Add("Origin", site);
            if (csrf is not null) request.Headers.Add("X-XSRF-TOKEN", csrf);
            return await client.SendAsync(request);
        }

        using (var response = await SubmitAsync(member, digest, origin, token))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await SubmitAsync(admin, digest, "https://outside.example", token))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await SubmitAsync(admin, digest, origin, null))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await SubmitAsync(admin, "../release.tar", origin, token))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await database.OperationJobs.AnyAsync());

        using var first = await SubmitAsync(admin, digest, origin, token);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var job = Assert.IsType<JobDto>(await first.Content.ReadFromJsonAsync<JobDto>());
        Assert.Equal(ReleaseAuditScan.JobType, job.JobType);
        Assert.Equal("Queued", job.State);
        Assert.EndsWith($"/api/v1/jobs/{job.Id:D}", first.Headers.Location?.ToString());
        using var replay = await SubmitAsync(admin, digest, origin, token);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(job.Id, (await replay.Content.ReadFromJsonAsync<JobDto>())?.Id);
        var different = (digest[0] == '0' ? "1" : "0") + digest[1..];
        using var conflict = await SubmitAsync(admin, different, origin, token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var stored = await database.OperationJobs.AsNoTracking().SingleAsync();
        Assert.Equal(job.Id, stored.Id);
        Assert.Equal(digest, ReleaseAuditScan.ReadDigest(stored.RequestJson));
        Assert.Equal("OperationRequested", (await database.OutboxMessages.SingleAsync()).MessageType);
        Assert.Equal("JOB_ACCEPTED", (await database.OperationJobEvents.SingleAsync()).MessageCode);
        var audit = await database.AuditEvents.SingleAsync(item => item.JobId == job.Id);
        Assert.Equal((ReleaseAuditScan.JobType, "Accepted", digest), (audit.Action, audit.Result, audit.TargetId));
        return job;
    }

    private static async Task VerifyScanDispatchAsync(
        PlatformDbContext database, DirectoryIdentity identity, JobDto job, string digest, string report)
    {
        var gateway = new ScanGateway(job.Id, digest, report);
        var leases = new ResourceLeaseManager(database);
        database.ChangeTracker.Clear();
        await Worker.Worker.DispatchOutbox(database, null!, gateway, null!, identity, null!, leases,
            "before-restart", NullLogger.Instance, default);
        var dispatched = await database.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == job.Id);
        Assert.Equal(job.Id, dispatched.AgentOperationId);
        Assert.Null(dispatched.CompletedAtUtc);
        Assert.NotNull((await database.OutboxMessages.AsNoTracking().SingleAsync()).LastErrorCode);
        Assert.Equal(1, gateway.Starts);

        // Move the lease clock beyond the previous worker's deadline.
        await database.ResourceOperationLeases.ExecuteUpdateAsync(
            update => update.SetProperty(lease => lease.LeaseExpiresAtUtc, DateTimeOffset.UtcNow.AddSeconds(-1)));
        database.ChangeTracker.Clear();
        await Worker.Worker.ReconcileAgentOperations(database, null!, gateway, leases, "after-restart", default);
        var completed = await database.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == job.Id);
        Assert.Equal("Succeeded", completed.State);
        Assert.Equal(1, gateway.Starts);
        Assert.Equal(1, gateway.Observations);
        using var result = JsonDocument.Parse(Assert.IsType<string>(completed.ResultJson));
        Assert.Equal(report, result.RootElement.GetProperty("reportSha256").GetString());
        Assert.False(await database.ResourceOperationLeases.AnyAsync());
        Assert.Equal(1, await database.AuditEvents.CountAsync(item => item.JobId == job.Id && item.Result == "Succeeded"));

        var operations = new OperationService(new JobRepository(database));
        var next = await operations.EnqueueReleaseAuditScanAsync("administrator", "test", digest, Guid.NewGuid().ToString("N"), default);
        gateway = new ScanGateway(next.Id, digest, report);
        database.ChangeTracker.Clear();
        await Worker.Worker.DispatchOutbox(database, null!, gateway, null!, identity, null!, leases, "after-restart", NullLogger.Instance, default);
        await operations.CancelAsync(next.Id, "administrator", default);
        database.ChangeTracker.Clear();
        await Worker.Worker.DispatchOutbox(database, null!, gateway, null!, identity, null!, leases, "after-restart", NullLogger.Instance, default);
        var canceled = await database.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == next.Id);
        Assert.Equal("Canceled", canceled.State);
        Assert.Equal(next.Id, canceled.AgentOperationId);
        Assert.Equal(1, gateway.Starts);
        Assert.Equal(1, gateway.Cancellations);
        Assert.Null(canceled.ResultJson);
        Assert.False(await database.ResourceOperationLeases.AnyAsync());
        Assert.Equal(1, await database.AuditEvents.CountAsync(item => item.JobId == next.Id && item.Result == "Canceled"));

        var retry = new JobRetryService(new JobRepository(database), null!, operations);
        var plan = await retry.PlanAsync(next.Id, null, default);
        Assert.Null(plan.Plan);
        Assert.Equal(digest, plan.Context.ResourceId);
        var replacement = await retry.RetryAsync(next.Id, "administrator", "test", Guid.NewGuid().ToString("N"),
            null, null, true, default);
        Assert.NotEqual(next.Id, replacement.Id);
        var queued = await database.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == replacement.Id);
        Assert.Equal("Queued", queued.State);
        Assert.Equal(digest, ReleaseAuditScan.ReadDigest(queued.RequestJson));
        Assert.Equal("Canceled", (await database.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == next.Id)).State);
    }

    // Inject a transport failure after the host accepts Start. The real detached
    // process and exact cancellation are exercised separately in the offline VM.
    private sealed class ScanGateway(Guid expectedJob, string digest, string report) : IReleaseAuditScanGateway
    {
        public int Starts { get; private set; }
        public int Observations { get; private set; }
        public int Cancellations { get; private set; }

        public Task<AgentOperationDto> StartAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken)
        {
            AssertBinding(jobId, releaseSha256);
            Starts++;
            throw new RpcException(new Status(StatusCode.Unavailable, "test lost Start reply"));
        }

        public Task<AgentOperationDto> ObserveAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken)
        {
            AssertBinding(jobId, releaseSha256);
            Observations++;
            return Task.FromResult(new AgentOperationDto(jobId.ToString("D"), "Succeeded", "Completed", 100,
                null, JsonSerializer.Serialize(new { releaseSha256, reportSha256 = report })));
        }

        public Task<AgentOperationDto> CancelAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken)
        {
            AssertBinding(jobId, releaseSha256);
            Cancellations++;
            return Task.FromResult(new AgentOperationDto(jobId.ToString("D"), "Canceled", "Canceled", 0, null));
        }

        private void AssertBinding(Guid jobId, string releaseSha256) =>
            Assert.Equal((expectedJob, digest), (jobId, releaseSha256));
    }

    [Fact]
    public async Task CatalogRejectsUnboundBytesAndDoesNotFollowSymlinks()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temporary = new TemporaryCatalog();
        var archive = CreateArchive();
        var digest = Convert.ToHexStringLower(SHA256.HashData(archive));
        var valid = temporary.Publish(digest, archive);
        var mismatched = new string('b', 64);
        temporary.Publish(mismatched, archive);
        var alias = new string('c', 64);
        File.CreateSymbolicLink(Path.Combine(temporary.Path, alias + ".zip"), valid);

        Assert.Null(await temporary.Catalog.ReadAsync(mismatched, default));
        Assert.Null(await temporary.Catalog.OpenAsync(mismatched, default));
        Assert.Null(await temporary.Catalog.OpenAsync(alias, default));
        await Assert.ThrowsAsync<ArgumentException>(() => temporary.Catalog.OpenAsync("../outside", default));
        var list = await temporary.Catalog.ListAsync(50, default);
        Assert.Equal(1, list.UnavailableReports);
        Assert.DoesNotContain(list.Reports, item => item.ReportSha256 == alias);
    }

    [Fact]
    public async Task OlderInventoryOnlyArchiveRemainsReadableAndDownloadable()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Environment.GetEnvironmentVariable("WHALEDECK_TEST_RELEASE_INVENTORY_ZIP");
        var archive = fixture is null ? CreateArchive(withFindings: false) : await File.ReadAllBytesAsync(fixture);
        var digest = Convert.ToHexStringLower(SHA256.HashData(archive));
        using var temporary = new TemporaryCatalog();
        temporary.Publish(digest, archive);
        var detail = Assert.IsType<ReleaseAuditDetail>(await temporary.Catalog.ReadAsync(digest, default));
        Assert.Null(detail.Report.ScannerVersion);
        Assert.Null(detail.Findings);
        Assert.NotEmpty(detail.Report.Images);
        var download = Assert.IsType<ReleaseAuditDownload>(await temporary.Catalog.OpenAsync(digest, default));
        await using var content = download.Content;
        Assert.Equal(digest, Convert.ToHexStringLower(await SHA256.HashDataAsync(content)));
    }

    [Fact]
    public void EveryReportRouteUsesAdministratorPolicyAndPrivateCachePolicy()
    {
        var type = typeof(ReleaseAuditsController);
        Assert.Equal("Administrator", type.GetCustomAttribute<AuthorizeAttribute>()?.Policy);
        Assert.True(type.GetCustomAttribute<ResponseCacheAttribute>()?.NoStore);
    }

    private static HttpClient Client(Uri server, TicketDataFormat tickets, string subject)
    {
        var identity = new ClaimsIdentity([new Claim("sub", subject)], CookieScheme);
        var ticket = tickets.Protect(new AuthenticationTicket(new ClaimsPrincipal(identity), CookieScheme));
        var client = new HttpClient { BaseAddress = server };
        client.DefaultRequestHeaders.Add("Cookie", "release-audit-test-session=" + ticket);
        return client;
    }

    private static byte[] CreateArchive(bool withFindings = true)
    {
        var manifest = $"sha256:{new string('1', 64)}";
        var remediation = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, scannedAt = "2026-12-08T06:22:43Z", findings = new[]
            {
                new { target = "app-api", manifestDigest = manifest, status = "open", fixedIn = ExampleFixVersions }
            }
        });
        var inventory = new Dictionary<string, object>
        {
            ["schemaVersion"] = 1,
            ["releaseSha256"] = new string('2', 64),
            ["sourceRevision"] = new string('3', 40),
            ["databaseRevision"] = new string('4', 40),
            ["platform"] = new { architecture = "amd64" },
            ["generator"] = new { name = "syft", version = "1.57.2" },
            ["images"] = new[] { new { target = "app-api", manifestDigest = manifest, packages = 23 } }
        };
        if (withFindings)
            inventory["scanner"] = new
            {
                name = "grype",
                version = "0.122.1",
                database = new { built = "2026-12-08T06:21:43Z" },
                remediationSha256 = Convert.ToHexStringLower(SHA256.HashData(remediation)),
                exceptionPolicySha256 = ExamplePolicySha256
            };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry("inventory.json").Open())
                JsonSerializer.Serialize(entry, inventory);
            if (withFindings)
            {
                using var entry = zip.CreateEntry("remediation.json").Open();
                entry.Write(remediation);
            }
        }
        return stream.ToArray();
    }

    private sealed class TemporaryCatalog : IDisposable
    {
        public string Path { get; } = System.IO.Directory.CreateTempSubdirectory("wd-release-audit-").FullName;
        public FileReleaseAuditCatalog Catalog => new(Path, GetEffectiveUser());

        public string Publish(string digest, byte[] archive)
        {
            var path = System.IO.Path.Combine(Path, digest + ".zip");
            File.WriteAllBytes(path, archive);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return path;
        }

        public void Dispose() => System.IO.Directory.Delete(Path, recursive: true);
    }

    private sealed class RecordedDownloads : IReleaseAuditReadAudit
    {
        public ConcurrentQueue<(string Subject, string Report, long Size)> Events { get; } = new();

        public Task RecordDownloadAsync(string subject, string traceId, string? sourceIp, ReleaseAuditSummary report,
            CancellationToken cancellationToken)
        {
            Events.Enqueue((subject, report.ReportSha256, report.SizeBytes));
            return Task.CompletedTask;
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

    [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
    private static extern uint GetEffectiveUser();
}
