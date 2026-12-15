using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Catalog;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Worker;

var install = args is ["--live", "--test-nginx"];
if ((!install && args is not ["--live"]) || !OperatingSystem.IsLinux())
    throw new InvalidOperationException("Run the dedicated Linux test launcher.");
var folder = await Console.In.ReadLineAsync() ?? "";
if (!System.Text.RegularExpressions.Regex.IsMatch(folder, @"\A/var/tmp/wd-catalog-[a-z0-9_]{8}\z"))
    throw new InvalidOperationException("Expected a new private QA socket directory.");
var connection = new NpgsqlConnectionStringBuilder
{
    Host = folder, Database = "wd_catalog_qa", Username = "postgres",
    Password = await Console.In.ReadLineAsync(), Pooling = false
};
var services = new ServiceCollection();
services.AddDbContext<PlatformDbContext>(options => options.UseNpgsql(connection.ConnectionString));
services.AddScoped<XuanyuanCatalogProvider>();
services.AddScoped<ICatalogRefresher>(s => s.GetRequiredService<XuanyuanCatalogProvider>());
var time = new CatalogTime();
var transport = new CatalogTransport();
services.AddSingleton<TimeProvider>(time);
services.AddSingleton<IHttpClientFactory>(transport);
await using var root = services.BuildServiceProvider();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct = deadline.Token;
await using (var scope = root.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
    await db.Database.MigrateAsync(ct);
    if (await db.CatalogSnapshots.AnyAsync(ct)) throw new InvalidOperationException("Expected a clean QA database.");
    var provider = scope.ServiceProvider.GetRequiredService<XuanyuanCatalogProvider>();
    var initial = await provider.GetPopularAsync(ct);
    if (!initial.IsFallback || initial.FetchedAtUtc is not null || transport.Requests != 0)
        throw new InvalidOperationException("An empty catalog read should use built-in suggestions without network access.");
    db.CatalogSnapshots.Add(new CatalogSnapshot
    {
        Provider = "xuanyuan", FetchedAtUtc = time.GetUtcNow().AddMinutes(-15), ExpiresAtUtc = time.GetUtcNow().AddMinutes(45),
        PayloadJson = """[{"Id":"legacy","Image":"library/legacy","TemplateId":"old","Installed":true}]"""
    });
    await db.SaveChangesAsync(ct);
    var prior = await provider.GetPopularAsync(ct);
    if (!prior.IsStale || prior.IsFallback || prior.Applications.Single().Installed ||
        prior.Applications.Single().TemplateId != "xuanyuan" || transport.Requests != 0)
        throw new InvalidOperationException("Legacy snapshot upgrade failed.");
}
using var worker = new CatalogRefreshWorker(root.GetRequiredService<IServiceScopeFactory>(), time,
    NullLogger<CatalogRefreshWorker>.Instance);
await worker.StartAsync(ct);
await using (var scope = root.CreateAsyncScope())
{
    var provider = scope.ServiceProvider.GetRequiredService<XuanyuanCatalogProvider>();
    var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
    for (var attempt = 0; attempt < 120 && await db.CatalogSnapshots.CountAsync(ct) == 1; attempt++)
        await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
    await worker.StopAsync(ct);
    var result = await provider.GetPopularAsync(ct);
    if (result.IsStale || result.IsFallback || result.Applications.Count <= 6 ||
        result.Applications.Select(item => item.Image).Distinct().Count() != result.Applications.Count ||
        result.ExpiresAtUtc - result.FetchedAtUtc != TimeSpan.FromHours(1) || transport.Requests != 1)
        throw new InvalidOperationException("Live ranking not confirmed. Check source availability and parser.");
    Console.WriteLine($"Live worker refresh PASS: {result.Applications.Count} unique images, {transport.Requests} download.");
    if (install) await CatalogInstallCheck.RunAsync(provider, ct);
    var fresh = await provider.RefreshAsync(ct);
    if (fresh != result.ExpiresAtUtc || transport.Requests != 1) throw new InvalidOperationException("Cache hit re-fetched.");
    transport.Offline = true;
    time.Advance();
    if (await provider.RefreshAsync(ct) is not null || transport.Requests != 2)
        throw new InvalidOperationException("Expected refresh failure.");
    var retained = await provider.GetPopularAsync(ct);
    if (!retained.IsStale || retained.IsFallback || retained.FetchedAtUtc != result.FetchedAtUtc ||
        !retained.Applications.SequenceEqual(result.Applications) || await db.CatalogSnapshots.CountAsync(ct) != 2 ||
        transport.Requests != 2)
        throw new InvalidOperationException("The last successful catalog was not preserved.");
    Console.WriteLine("PostgreSQL commit, legacy upgrade, fresh cache and offline retention PASS");
}

internal sealed class CatalogTime : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance() => _now = _now.AddHours(2);
}

internal sealed class CatalogTransport : IHttpClientFactory
{
    public bool Offline { get; set; }
    public int Requests { get; private set; }

    public HttpClient CreateClient(string name)
    {
        if (name != "Xuanyuan") throw new InvalidOperationException("Unexpected source.");
        Requests++;
        if (Offline) throw new HttpRequestException("Simulated network outage after the real refresh");
        var client = new HttpClient { BaseAddress = new Uri("https://xuanyuan.cloud/"),
            Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WhaleDeck/0.1 (+internal-workstation)");
        return client;
    }
}
