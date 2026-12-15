using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Worker;

[SupportedOSPlatform("linux")]
internal static class NativeWebsiteWorkerProbe
{
    internal static async Task RunAsync(WebsitePublicationRpcHost host, string lab, string user, string root, int port, Guid siteId)
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_WORKER_CONNECTION"));
        Require(connection.Database is not null && Regex.IsMatch(connection.Database, "^wdv_sites_[a-f0-9]{16}$") &&
            connection.Username == "wd_site_worker" && connection.Password is null, "dedicated owner connection");
        await using (var native = new NpgsqlConnection(connection.ConnectionString))
        {
            await native.OpenAsync();
            await using var query = new NpgsqlCommand("""
                SELECT NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication) AND pg_get_userbyid(d.datdba)=current_user
                FROM pg_roles r CROSS JOIN pg_database d WHERE r.rolname=current_user AND d.datname=current_database()
                """, native);
            Require((bool)(await query.ExecuteScalarAsync())!, "actual application owner is not privileged");
        }
        await using var rpc = await RegisteredWebsiteRpcProbe.OpenAsync(host, lab, user, "w");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Websites:Enabled"] = "true" }).Build();
        var sessions = new MemoryBffSessionStorage(TimeProvider.System); var directory = new CurrentDirectory();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(TimeProvider.System); services.AddSingleton<ILoginSessionRegistry>(sessions);
        services.AddSingleton<IPrivilegedIdentityDirectory>(directory); services.AddSingleton(rpc.Gateway);
        services.AddDbContextPool<PlatformDbContext>(options => options.UseNpgsql(connection.ConnectionString, pg => pg.EnableRetryOnFailure(3)));
        services.AddWebsitePublicationExecution(configuration);
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await db.Database.MigrateAsync(); Require(!db.Database.HasPendingModelChanges(), "formal migrations match runtime model");
        }
        var actor = new TerminalActor("synthetic-worker-owner", null, [], BffSessionValidation.Binding(new string('a', 64)), "native-worker-publication", null);
        Require(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default), "current BFF session exists");
        var policy = await rpc.Gateway.GetWebsitePublicationPolicyAsync(default);
        var protector = new WebsitePublicationPlanProtector(new EphemeralDataProtectionProvider());
        await Draft(1, "worker.example");
        // A legacy, unconfirmed intent must not be picked up by the actual Worker queue.
        await using (var scope = provider.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IWebsitePublicationRepository>();
            var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            var command = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), siteId, 1, 0, 0, "Publish", policy.Runtime);
            var raw = await repository.EnqueueAsync(command, policy.ProtectedListeners, ct => auth.RequireAdministratorAsync(actor, ct), default);
            Require(await scope.ServiceProvider.GetRequiredService<IWebsitePublicationWorkSource>().NextAsync(default) is null, "unconfirmed queue entry ignored");
            await repository.CancelQueuedAsync(actor, raw.Id, raw.Version, ct => auth.RequireAdministratorAsync(actor, ct), default);
        }
        var first = await Confirm(1, 0);
        var before = Hashes(root);
        await using (var scope = provider.CreateAsyncScope())
        {
            var disabled = new WebsitePublicationJobDispatcher(new(false), scope.ServiceProvider.GetRequiredService<IWebsitePublicationWorkSource>(),
                scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>(), scope.ServiceProvider.GetRequiredService<IWebsitePublicationRepository>(),
                rpc.Gateway, rpc.Gateway);
            Require(await disabled.TickAsync(default) is null, "disabled Worker does not dispatch");
        }
        using (var ownerCheck = NewWorker())
        {
            directory.Administrator = false;
            await Denied(() => ownerCheck.DispatchOnceAsync(default)); directory.Administrator = true;
            await sessions.RemoveAsync(actor.LoginBinding, null, default);
            await Denied(() => ownerCheck.DispatchOnceAsync(default));
            Require(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default), "controlled BFF fixture restored");
        }
        Require(rpc.ApplyCalls == 0 && before == Hashes(root), "authority and feature refusals precede physical dispatch");
        using (var worker = NewWorker())
        {
            await worker.StartAsync(default); await WaitState(first.Id, "Applied"); await worker.StopAsync(default);
        }
        Require(rpc.ApplyCalls == 1, "actual BackgroundService dispatched exactly once");
        await Http("worker.example", 200, await Generation(first.Id));
        await AssertCompleted(first.Id, 1);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await NativeWebsiteMonitorUpgradeProbe.RunAsync(db, siteId, actor.Subject);
            var check = new WebsiteHomepage(scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>(),
                new WebsiteTrafficReader(db), new WebsitePublicationRepository(db, TimeProvider.System), rpc.Gateway,
                new(true), TimeProvider.System);
            foreach (var listener in new[] { 0, 1 })
            {
                var page = await check.CheckAsync(actor, siteId, 1, listener, 0, default);
                Require(page.Observation is { Result: "Response", Status: 200, Tls: false } &&
                    page.ListenerIndex == listener, "published plain HTTP homepage on each loopback listener");
            }
        }
        var firstFiles = Hashes(root);
        using (var worker = NewWorker()) Require(await worker.DispatchOnceAsync(default) is null, "settled task not dispatched again");
        Require(firstFiles == Hashes(root) && rpc.ApplyCalls == 1, "settled Worker replay is read-free and effect-free");
        await Draft(2, "worker-two.example"); var second = await Confirm(2, 1);
        rpc.AbortNextApplyReply();
        using (var worker = NewWorker())
        {
            await worker.StartAsync(default);
            await rpc.AbortedResponse.WaitAsync(TimeSpan.FromSeconds(45));
            await worker.StopAsync(default);
        }
        Require(rpc.ApplyCalls == 2, "second actual host Apply completed before socket abort");
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var row = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == second.Id);
            Require(row.State == "Executing" && row.RootStartedAtUtc is not null, "lost transport response keeps SQL execution fenced");
            var current = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync();
            Require(current.ActiveIntentId == row.Id && current.PublishedVersion == 1, "SQL has not fabricated host success");
        }
        await Http("worker-two.example", 200, await Target(second.Id));
        var appliedFiles = Hashes(root);
        using (var freshWorker = NewWorker())
        {
            await freshWorker.StartAsync(default); await WaitState(second.Id, "Applied"); await freshWorker.StopAsync(default);
        }
        Require(rpc.ApplyCalls == 2 && appliedFiles == Hashes(root), "fresh Worker only inspects the permanent receipt without host work");
        await AssertCompleted(second.Id, 2);
        await Http("worker.example", 404, await Generation(second.Id));
        var result = new { actualOwnerRoleAndFormalMigrations = true, productionRetryPolicyEnabled = true,
            actualBackgroundWorkerAndPrivateUdsRootNginxSql = true, rawUnconfirmedIntentIgnored = true,
            disabledAndCurrentAdminAndBffRefusedBeforeApply = true, actualHttpChecks = 3, plainHomepageChecks = 2, monitorUpgradeChecked = true, actualApplyCalls = rpc.ApplyCalls,
            actualConnectionAbortedAfterHostReceipt = true, executingSqlFenceRetainedOnLostResponse = true,
            freshWorkerOnlyInspectedPermanentReceipt = true, rootBytesKeptOnReconcile = true,
            currentBffUsesProductionStorageWithControlledIdentityDirectory = true, notAuthentikLoginOrInstalledPublicUi = true,
            wholeGoalComplete = false };
        File.WriteAllText(Path.Combine(lab, "worker-scenarios.json"), JsonSerializer.Serialize(result));
        await NativeWebsiteTlsWorkerProbe.RunAsync(provider, rpc, actor, policy, siteId, root, lab);
        await NativeWebsiteTlsHttpProbe.RunAsync(provider, rpc, policy, siteId, lab, sessions,
            administrator => directory.Administrator = administrator, unavailable => directory.Unavailable = unavailable);
        await NativeWebsiteCertificateStageProbe.RunAsync(provider, rpc, actor, policy, siteId, root, lab, sessions,
            administrator => directory.Administrator = administrator);

        WebsitePublicationWorker NewWorker() => new(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebsitePublicationWorker>.Instance);
        async Task Denied(Func<Task> action)
        { try { await action(); } catch (UnauthorizedAccessException) { return; } throw new InvalidOperationException("Expected current owner authority refusal"); }
        async Task Draft(long version, string name)
        {
            await using var scope = provider.CreateAsyncScope(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            await scope.ServiceProvider.GetRequiredService<IWebsiteDraftRepository>().WriteAsync(WebsiteDraftWrite.Create(actor, Guid.NewGuid(),
                version == 1 ? "Create" : "Replace", version - 1, "真实Worker静态站点", policy.Runtime.ContentRootId,
                new(siteId, [new("127.0.0.1", port), new("::1", port)], [name])), policy.ProtectedListeners,
                ct => auth.RequireAdministratorAsync(actor, ct), default);
        }
        async Task<WebsitePublicationView> Confirm(long version, long published)
        {
            await using var scope = provider.CreateAsyncScope();
            var planning = new WebsitePublicationPlanning(scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>(),
                scope.ServiceProvider.GetRequiredService<IWebsitePublicationPlanningRepository>(), protector, await rpc.Gateway.GetWebsitePublicationPolicyAsync(default));
            var plan = await planning.PrepareAsync(actor, Guid.NewGuid(), siteId, version, published, published, "Publish", default);
            return await planning.ConfirmAsync(actor, plan.Confirmation, true, default);
        }
        async Task WaitState(Guid id, string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (true)
            {
                await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                if (await db.WebsitePublicationIntents.AsNoTracking().AnyAsync(row => row.Id == id && row.State == expected, timeout.Token)) return;
                await Task.Delay(50, timeout.Token);
            }
        }
        async Task AssertCompleted(Guid id, long version)
        {
            await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var current = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync();
            var published = await db.WebsitePublishedSites.AsNoTracking().SingleAsync();
            Require(current.ActiveIntentId is null && current.PublishedVersion == version && published.Version == version && published.IsActive, "SQL confirmed published revision and cleared host fence");
            Require((await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == id)).State == "Succeeded", "actual job result succeeded");
            Require(!await db.OutboxMessages.AsNoTracking().AnyAsync(row => row.MessageType == "WebsitePublicationRequested" && row.ProcessedAtUtc == null),
                "only settled website outbox entries completed");
        }
        async Task<string> Target(Guid id)
        { await using var scope = provider.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == id)).TargetGeneration; }
        async Task<string> Generation(Guid id) => await Target(id);
        async Task Http(string name, int status, string generation)
        {
            using var handler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), port).Uri);
            request.Headers.Host = name; using var response = await client.SendAsync(request);
            Require((int)response.StatusCode == status && response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == generation, "actual Worker published host HTTP");
            if (status == 200) Require(await response.Content.ReadAsStringAsync() == "synthetic-site-one\n", "actual registered content served");
        }
    }

    private sealed class CurrentDirectory : IPrivilegedIdentityDirectory
    {
        internal bool Administrator { get; set; } = true;
        internal bool Unavailable { get; set; }
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Unavailable) throw new UnauthorizedAccessException("Directory not ready", new IdentityDirectoryUnavailableException());
            return Task.FromResult(new CurrentUserDto(subject, name, [], Administrator, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
    private static string Hashes(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
    private static void Require(bool valid, string detail) { if (!valid) throw new InvalidOperationException("Actual website Worker proof failed: " + detail); }
}
