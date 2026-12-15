using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grpc.Core;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Infrastructure.Catalog;

public sealed partial class CatalogVersions(ICatalogProvider snapshot, IAgentGateway agent, IHttpClientFactory clients)
    : ICatalogVersions
{
    private const int PageSize = 20;

    public async Task<CatalogTagPageDto?> ListAsync(string id, string repository, string source, int page,
        string? filter, CancellationToken cancellationToken)
    {
        filter = filter?.Trim() ?? "";
        if (page is < 1 or > 10000 || source is not ("local" or "hub") ||
            filter.Length > 128 || filter.Length != 0 && !FilterPattern().IsMatch(filter) ||
            repository.Length > 200 || !RepositoryPattern().IsMatch(repository))
            return new("invalid", []);

        // Re-read the same ranking used to open the dialog. A slug can refer to a different image after a refresh.
        if (BundledApplications.All.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return null;
        var current = await snapshot.GetPopularAsync(cancellationToken);
        if (!current.Applications.Any(item => item.Id == id && item.Image == repository &&
                item.Source is "xuanyuan" or "builtin")) return null;
        var canonical = repository.Contains('/') ? repository : "library/" + repository;
        try
        {
            if (source == "local")
            {
                var resources = await agent.ListResourcesAsync("images", cancellationToken);
                var tags = resources.SelectMany(row => (row.Attributes.GetValueOrDefault("tags") ?? "").Split(','))
                    .Select(reference => ReadLocalTag(reference, canonical))
                    .OfType<string>().Where(tag => UsableTag(tag, repository, filter))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Skip((page - 1) * PageSize).Take(PageSize + 1).ToArray();
                return new("ok", tags.Take(PageSize).ToArray(), tags.Length > PageSize);
            }

            var parts = canonical.Split('/');
            if (parts.Length != 2) return new("unsupported", []);
            using var client = clients.CreateClient("DockerHubTags");
            var path = FormattableString.Invariant(
                $"v2/namespaces/{parts[0]}/repositories/{parts[1]}/tags?page_size={PageSize}&page={page}");
            if (filter.Length > 0) path += "&name=" + Uri.EscapeDataString(filter);
            using var response = await client.GetAsync(path, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return new("limited", []);
            if (response.StatusCode == HttpStatusCode.NotFound) return new("not-found", []);
            if (response.StatusCode != HttpStatusCode.OK) return new("unavailable", []);
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            var items = body.RootElement.GetProperty("results");
            if (items.GetArrayLength() > PageSize) return new("unavailable", []);
            var compatible = new List<string>();
            foreach (var row in items.EnumerateArray())
            {
                if (row.GetProperty("name").GetString() is not { } name || !UsableTag(name, repository, filter) ||
                    row.GetProperty("tag_status").GetString() != "active") continue;
                if (row.GetProperty("images").EnumerateArray().Any(image =>
                        image.GetProperty("os").GetString() == "linux" &&
                        image.GetProperty("architecture").GetString() == "amd64" &&
                        image.GetProperty("status").GetString() == "active"))
                    compatible.Add(name);
            }
            // Pagination uses only the next page number. Never request a URL supplied by the response.
            var more = body.RootElement.GetProperty("next").ValueKind == JsonValueKind.String && page < 10000;
            return new("ok", compatible.Distinct(StringComparer.Ordinal).ToArray(), more);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException
                or InvalidOperationException or RpcException or IOException or SocketException)
        {
            return new("unavailable", []);
        }
    }

    private static string? ReadLocalTag(string reference, string canonical)
    {
        var colon = reference.LastIndexOf(':');
        if (colon <= 0) return null;
        var repository = reference[..colon];
        if (repository.StartsWith("docker.io/", StringComparison.Ordinal)) repository = repository[10..];
        if (!repository.Contains('/')) repository = "library/" + repository;
        return repository == canonical ? reference[(colon + 1)..] : null;
    }

    private static bool UsableTag(string tag, string repository, string filter) =>
        tag.Length is > 0 and <= 128 && repository.Length + 1 + tag.Length <= 255 &&
        TagPattern().IsMatch(tag) && !tag.Contains("..", StringComparison.Ordinal) &&
        tag.Contains(filter, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:[._/]|__|-+)[a-z0-9]+)*\z", RegexOptions.CultureInvariant, 250)]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex FilterPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
