using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

// A daemon scan may take longer than the gateway timeout. Pollers share one
// bounded request and retain only the aggregate, never Docker labels or commands.
public sealed class DockerStorageUsage
{
    private readonly Lock _gate = new();
    private readonly Func<Task<ResourceCollectionResponse>> _query;
    private Task<ResourceCollectionResponse>? _current;
    private long _completed;

    public DockerStorageUsage() : this(QueryAsync) { }
    internal DockerStorageUsage(Func<Task<ResourceCollectionResponse>> query) => _query = query;

    internal async Task<ResourceCollectionResponse> ReadAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Task<ResourceCollectionResponse> pending;
        lock (_gate)
        {
            if (_current is null || (_current.IsCompleted && Environment.TickCount64 - _completed >= 60000))
                _current = RefreshAsync();
            pending = _current;
        }
        try { return (await pending.WaitAsync(TimeSpan.FromSeconds(3), cancellation)).Clone(); }
        catch (TimeoutException)
        {
            return new() { Resources = { Row("summary", "Running") } };
        }
    }

    private async Task<ResourceCollectionResponse> RefreshAsync()
    {
        try
        {
            var result = await _query();
            var timestamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            foreach (var row in result.Resources) row.Attributes["sampledAt"] = timestamp;
            return result;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidDataException or OverflowException or SocketException)
        {
            return new() { Resources = { Row("summary", "Unavailable") } };
        }
        finally { _completed = Environment.TickCount64; }
    }

    internal static HttpClient CreateDaemonClient(int limit) => new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint("/var/run/docker.sock"), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        }) { MaxResponseContentBufferSize = limit, Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<ResourceCollectionResponse> QueryAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var client = CreateDaemonClient(16 * 1024 * 1024);
        using var response = await client.GetAsync("http://localhost/system/df?type=image&type=build-cache&verbose=false", timeout.Token);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
    }

    private sealed record Summary(long? TotalCount, long? TotalSize, long? Reclaimable, long? ActiveCount);
    private sealed record CacheEntry(long? Size, bool? Shared);
    private sealed record Usage(Summary? ImageUsage, JsonElement BuildCacheUsage, long? LayersSize, JsonElement Images, CacheEntry[]? BuildCache);

    internal static ResourceCollectionResponse Parse(ReadOnlySpan<byte> json)
    {
        var usage = JsonSerializer.Deserialize<Usage>(json) ?? throw new InvalidDataException();
        var images = usage.ImageUsage;
        if (images == null && usage.Images.ValueKind == JsonValueKind.Array)
            images = new(usage.Images.GetArrayLength(), usage.LayersSize, null, null);
        var cache = CacheSummary(usage.BuildCacheUsage, usage.BuildCache, new Summary(0, 0, 0, 0));
        var entries = usage.BuildCache;
        if (entries != null && entries.All(entry => entry?.Size is >= 0))
        {
            cache ??= new(entries.Length, entries.Sum(entry => entry.Size!.Value), null, null);
        }
        var imageRow = Aggregate("images", images);
        var cacheRow = Aggregate("build-cache", cache);
        if (entries != null && cache?.TotalCount == entries.Length &&
            entries.All(entry => entry?.Size is >= 0 && entry.Shared.HasValue) &&
            entries.Sum(entry => entry.Size!.Value) == cache.TotalSize)
        {
            var shared = entries.Where(entry => entry.Shared == true).Sum(entry => entry.Size!.Value);
            cacheRow.Attributes["sharedBytes"] = shared.ToString(CultureInfo.InvariantCulture);
        }
        return new() { Resources = { imageRow, cacheRow } };
    }

    // Docker omits zero-valued counters. A fresh daemon returns {"BuildCacheUsage":{}}.
    internal static T? CacheSummary<T>(JsonElement value, Array? legacy, T empty) where T : class
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (value.EnumerateObject().Any()) return value.Deserialize<T>();
        if (legacy is { Length: > 0 }) throw new InvalidDataException("Conflicting Docker cache inventories.");
        return empty;
    }

    private static ResourceSnapshot Aggregate(string name, Summary? summary)
    {
        if (summary?.TotalCount is not >= 0 || summary.TotalSize is not >= 0) return Row(name, "Unavailable");
        var row = Row(name, "Complete");
        row.Attributes["count"] = summary.TotalCount.Value.ToString(CultureInfo.InvariantCulture);
        row.Attributes["sizeBytes"] = summary.TotalSize.Value.ToString(CultureInfo.InvariantCulture);
        if (summary.Reclaimable is >= 0 && summary.Reclaimable <= summary.TotalSize)
            row.Attributes["reclaimableBytes"] = summary.Reclaimable.Value.ToString(CultureInfo.InvariantCulture);
        if (summary.ActiveCount is >= 0 && summary.ActiveCount <= summary.TotalCount)
            row.Attributes["activeCount"] = summary.ActiveCount.Value.ToString(CultureInfo.InvariantCulture);
        return row;
    }

    private static ResourceSnapshot Row(string key, string state) => new()
    {
        ResourceId = "docker-usage:" + key, DisplayName = key, ResourceType = "DockerUsage", State = state, ProtectedResource = true
    };
}
