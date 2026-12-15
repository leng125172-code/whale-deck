using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.Infrastructure.Catalog;

public sealed partial class XuanyuanCatalogProvider(IHttpClientFactory httpClientFactory, PlatformDbContext dbContext,
    TimeProvider time) : ICatalogProvider, ICatalogRefresher
{
    private const string Provider = "xuanyuan-popular-v2";
    private const string LegacyProvider = "xuanyuan";
    private const int MaximumEntries = 256;

    // Reads never contact the upstream service. A legacy six-item snapshot remains useful when upgrading offline.
    public async Task<CatalogResultDto> GetPopularAsync(CancellationToken cancellationToken)
    {
        var snapshots = await dbContext.CatalogSnapshots.AsNoTracking()
            .Where(item => item.Provider == Provider || item.Provider == LegacyProvider)
            .OrderByDescending(item => item.FetchedAtUtc).Take(3).ToListAsync(cancellationToken);
        foreach (var cached in snapshots)
        {
            if (ReadSnapshot(cached) is { } result) return result;
        }
        return new(Fallback(), null, true, IsFallback: true);
    }

    public async Task<DateTimeOffset?> RefreshAsync(CancellationToken cancellationToken)
    {
        var cached = await dbContext.CatalogSnapshots.AsNoTracking().Where(item => item.Provider == Provider)
            .OrderByDescending(item => item.FetchedAtUtc).FirstOrDefaultAsync(cancellationToken);
        if (cached is not null && ReadSnapshot(cached) is { IsStale: false }) return cached.ExpiresAtUtc;
        CatalogApplicationDto[] applications;
        try
        {
            using var client = httpClientFactory.CreateClient("Xuanyuan");
            var html = await client.GetStringAsync("popular", cancellationToken);
            applications = Parse(html);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or RegexMatchTimeoutException)
        {
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (applications.Length == 0) return null;
        var now = time.GetUtcNow();
        var snapshot = new CatalogSnapshot
        {
            Provider = Provider, FetchedAtUtc = now, ExpiresAtUtc = now.AddHours(1),
            PayloadJson = JsonSerializer.Serialize(applications)
        };
        dbContext.CatalogSnapshots.Add(snapshot);
        await dbContext.SaveChangesAsync(cancellationToken);
        return snapshot.ExpiresAtUtc;
    }

    private CatalogResultDto? ReadSnapshot(CatalogSnapshot snapshot)
    {
        if (snapshot.PayloadJson.Length > 1024 * 1024) return null;
        try
        {
            var rows = JsonSerializer.Deserialize<CatalogApplicationDto?[]>(snapshot.PayloadJson);
            if (rows is not { Length: > 0 and <= MaximumEntries }) return null;
            // Trust only repository names, never stored installation state, commands, template IDs or icons.
            var entries = Entries(rows.Select(row => row?.Image ?? ""));
            if (entries.Length != rows.Length) return null;
            return new(entries, snapshot.FetchedAtUtc,
                snapshot.Provider == LegacyProvider || snapshot.ExpiresAtUtc <= time.GetUtcNow(), snapshot.ExpiresAtUtc);
        }
        catch (JsonException) { return null; }
    }

    private static CatalogApplicationDto[] Parse(string html) =>
        Entries(ApplicationLinkPattern().Matches(html).Select(match => match.Groups["id"].Value));

    private static CatalogApplicationDto[] Entries(IEnumerable<string> repositories)
    {
        var images = repositories.Where(IsRepository).Distinct(StringComparer.Ordinal).Take(MaximumEntries + 1).ToArray();
        if (images.Length > MaximumEntries) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var applications = new List<CatalogApplicationDto>(images.Length);
        foreach (var image in images)
        {
            var id = SlugCharacterPattern().Replace(image, "-").Trim('-');
            if (id.Length > 64 || !seen.Add(id))
            {
                var suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(image)))[..12];
                id = id[..Math.Min(51, id.Length)] + "-" + suffix;
                if (!seen.Add(id)) return [];
            }
            var name = image.StartsWith("library/", StringComparison.Ordinal) ? image[8..] : image;
            applications.Add(new(id, name, Description(image), image, "latest", null, false, null,
                TemplateId: image is "library/nginx" or "nginx" ? "nginx-rootless" : "xuanyuan",
                Category: Category(image)));
        }
        return applications.ToArray();
    }

    private static bool IsRepository(string name)
    {
        if (name.Length is < 1 or > 200 || !RepositoryPattern().IsMatch(name)) return false;
        var slash = name.IndexOf('/');
        return slash < 0 || name[..slash] != "localhost" && !name.AsSpan(0, slash).Contains('.');
    }

    private static string Category(string image) => image switch
    {
        "library/nginx" or "library/httpd" or "openresty/openresty" or "library/caddy" => "网站与代理",
        "library/mysql" or "library/mariadb" or "library/postgres" or "library/mongo" or
            "library/redis" or "valkey/valkey" => "数据库与缓存",
        "library/openjdk" or "library/eclipse-temurin" or "library/node" or "library/python" or
            "library/tomcat" or "library/golang" or "library/php" => "运行环境",
        "vllm/vllm-openai" or "ollama/ollama" or "lmsysorg/sglang" or "flowiseai/flowise" or "1panel/maxkb" => "AI",
        "gitlab/gitlab-ce" or "louislam/uptime-kuma" or "library/jenkins" => "开发与运维",
        "linuxserver/obsidian" => "办公",
        _ => "其他"
    };

    private static string Description(string image) => image switch
    {
        "library/nginx" => "提供静态网站和反向代理服务。",
        "library/mysql" or "library/mariadb" or "library/postgres" => "关系型数据库",
        "library/redis" or "valkey/valkey" => "内存数据库与缓存",
        "library/mongo" => "文档数据库",
        "louislam/uptime-kuma" => "监测网站和服务是否可用。",
        "gitlab/gitlab-ce" => "托管代码仓库和合并请求。",
        _ => image
    };

    private static CatalogApplicationDto[] Fallback() =>
    [
        new("openresty", "OpenResty", "网站和反向代理", "openresty/openresty", "latest", null, false, null, "builtin", Category: "网站与代理"),
        new("mysql", "MySQL", "关系型数据库", "mysql", "latest", null, false, null, "builtin", Category: "数据库与缓存"),
        new("valkey", "Valkey", "内存数据库与缓存", "valkey/valkey", "latest", null, false, null, "builtin", Category: "数据库与缓存"),
        new("maxkb", "MaxKB", "知识库", "1panel/maxkb", "latest", null, false, null, "builtin", Category: "AI"),
        new("mongo", "MongoDB", "文档数据库", "mongo", "latest", null, false, null, "builtin", Category: "数据库与缓存"),
        new("postgres", "PostgreSQL", "关系型数据库", "postgres", "latest", null, false, null, "builtin", Category: "数据库与缓存")
    ];

    [GeneratedRegex("""\bhref\s*=\s*["'](?:https://xuanyuan\.cloud)?/(?:zh/r|r|image|images|detail)/(?<id>[a-z0-9._/-]{1,200})/?(?:[?#][^"'<>]{0,256})?["']""",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ApplicationLinkPattern();

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:[._/]|__|-+)[a-z0-9]+)*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex SlugCharacterPattern();
}
