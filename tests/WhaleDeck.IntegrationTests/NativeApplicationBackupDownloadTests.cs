using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Security;
using WhaleDeck.Infrastructure.Identity;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Api.Files;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class NativeApplicationBackupDownloadTests
{
    [NativePostgresFact]
    public async Task DownloadRequiresMatchingReceiptAndWithholdsTailOnRevocationOrStreamFailure()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_backup_[a-f0-9]{16}$"))
            throw new InvalidOperationException("Requires an isolated download database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var app = new ManagedResource { ResourceType = "ComposeApplication", ExternalId = "application:fixture",
            DisplayName = "fixture", ProtectionLevel = "Managed", Source = "Validation" };
        var job = new OperationJob { JobType = "applications.backup", ActorSubject = "fixture", State = "Succeeded",
            ResourceId = app.Id, IdempotencyKey = Guid.NewGuid().ToString("N") };
        var digest = new string('a', 64);
        var row = new BackupRecord { JobId = job.Id, InstanceResourceId = app.Id, Status = "Succeeded",
            SizeBytes = 120, Checksum = digest, ChecksumAlgorithm = "SHA256", RelativePath = $"fixture/{job.Id:N}.tar.gz",
            VerifiedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow };
        job.ResultJson = JsonSerializer.Serialize(new { slug = "fixture", backupId = job.Id.ToString("N"), relativePath = row.RelativePath,
            checksum = digest, checksumAlgorithm = "SHA256", sizeBytes = 120, verified = true });
        db.AddRange(app, job, row);
        await db.SaveChangesAsync();
        var repository = new ApplicationBackupExportRepository(db);
        var identity = new Identity();
        var gateway = new Gateway();
        var authorization = new FileManagementService(null!, null!, null!, identity, TimeProvider.System);
        var service = new ApplicationBackupDownload(repository, gateway, authorization, TimeProvider.System);
        var actor = new TerminalActor("fixture", "fixture", [], new string('A', 64), "verification", null);
        using var body = new MemoryStream();
        var response = new DefaultHttpContext().Response;
        response.Body = body;
        Task Run(string version) => FileHttpTransport.CopyBackupVerifiedAsync(
            service.ReadAsync(actor, row.Id, version, () => Task.FromResult(actor), default), response, version, default);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Run(new string('b', 64)));
        app.ProtectionLevel = "Protected";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Run(digest));
        app.ProtectionLevel = "Managed";
        row.ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Run(digest));
        Assert.Equal(0, gateway.Starts);
        row.ExpiresAtUtc = null;
        await db.SaveChangesAsync();
        gateway.BeforeFinish = () => identity.Admin = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(digest));
        Assert.Equal(0, body.Length);
        identity.Admin = true;
        gateway.BeforeFinish = null;
        gateway.CorruptDigest = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(digest));
        Assert.Equal(0, body.Length);
        gateway.CorruptDigest = false;
        await Run(digest);
        Assert.Equal(10240, body.Length);
        Assert.Equal("no-store", response.Headers.CacheControl.ToString());
        var audits = await db.AuditEvents.AsNoTracking().Where(a => a.TargetId == row.Id.ToString("D")).ToListAsync();
        Assert.Equal(3, audits.Count(a => a.Result == "Rejected"));
        Assert.Equal(3, audits.Count(a => a.Result == "Started"));
        Assert.Equal(2, audits.Count(a => a.Result == "Incomplete"));
        Assert.Single(audits, a => a.Result == "Validated");
        Assert.All(audits, a => Assert.DoesNotContain(digest, a.DetailJson, StringComparison.Ordinal));
        await CheckBrowserSession(service, gateway, row.Id, digest);
    }

    private static async Task CheckBrowserSession(ApplicationBackupDownload service, Gateway gateway, Guid id, string digest)
    {
        var protection = new EphemeralDataProtectionProvider();
        var store = new ServerSideTicketStore(new MemoryBffSessionStorage(TimeProvider.System), protection, TimeProvider.System);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication("Cookies").AddCookie(options =>
        {
            options.DataProtectionProvider = protection;
            options.SessionStore = store;
            options.Cookie.Name = "fixture";
        });
        await using var provider = services.BuildServiceProvider();
        var settings = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        var login = new TerminalCookieIdentity(settings);
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = "GET";
        context.Request.Host = new HostString("192.0.2.1", 8080);
        context.Request.Scheme = "http";
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "fixture")], "Cookies"));
        await context.SignInAsync("Cookies", principal, new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1) });
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        var reference = await login.ReadAsync(context);
        var controller = new ApplicationBackupDownloadsController(service, login)
            { ControllerContext = new ControllerContext { HttpContext = context } };
        context.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.IsType<ForbidResult>(await controller.Download(id, digest));
        context.Request.Headers.Remove("Sec-Fetch-Site");
        context.Request.Headers.Referer = "http://192.0.2.1:8080/applications";
        context.Request.Headers.Origin = "https://other.invalid";
        Assert.IsType<ForbidResult>(await controller.Download(id, digest));
        context.Request.Headers.Remove("Origin");
        context.Request.Headers.Range = "bytes=1-2";
        Assert.IsType<BadRequestResult>(await controller.Download(id, digest));
        context.Request.Headers.Remove("Range");
        using var stream = new MemoryStream();
        context.Response.Body = stream;
        Assert.IsType<EmptyResult>(await controller.Download(id, digest));
        Assert.Equal(10240, stream.Length);
        stream.SetLength(0);
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        gateway.Logout = () => store.RemoveAsync(reference.Key);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.Download(id, digest));
        Assert.Equal(0, stream.Length);
    }

    private sealed class Gateway : IApplicationBackupExportGateway
    {
        public int Starts { get; private set; }
        public Func<Task>? Logout { get; set; }
        public Action? BeforeFinish { get; set; }
        public bool CorruptDigest { get; set; }

        public async IAsyncEnumerable<FileDownloadPart> ExportAsync(TerminalActor actor, ApplicationBackupExport backup,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Starts++;
            await Task.Yield();
            var bytes = new byte[10240];
            yield return new("metadata", new($"{backup.JobId:N}.tar", "File", bytes.Length, 0, backup.Checksum, "0600", false),
                default, 0, "", "", 0);
            yield return new("chunk", null, bytes, 0, "", "", 0);
            BeforeFinish?.Invoke();
            if (Logout is not null) await Logout();
            yield return new("end", null, default, 0, CorruptDigest ? new string('B', 64) : Convert.ToHexString(SHA256.HashData(bytes)),
                backup.Checksum, bytes.Length);
        }
    }

    private sealed class Identity : IIdentityDirectory
    {
        public bool Admin { get; set; } = true;
        public Task<CurrentUserDto> ResolveCurrentAsync(string subject, string? name, IReadOnlyCollection<string> groups, CancellationToken cancellationToken) =>
            Task.FromResult(new CurrentUserDto(subject, name, groups, Admin, DateTimeOffset.UtcNow.AddHours(2)));
        public Task<IReadOnlyCollection<ManagedResourceDto>> ListUsersAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<ManagedResourceDto>> ListGroupsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<ManagedResourceDto>> ListSsoApplicationsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
