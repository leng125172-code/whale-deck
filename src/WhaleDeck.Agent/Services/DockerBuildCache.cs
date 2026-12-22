using System.Globalization;
using System.Text.Json;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class DockerBuildCache
{
    private readonly DockerStorageUsage _scan = new(QueryAsync);
    private static readonly int[] RetentionDays = [3, 7, 30, 90];

    public Task<ResourceCollectionResponse> ReadAsync(CancellationToken token) => _scan.ReadAsync(token);

    internal static async Task<ResourceCollectionResponse> QueryAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var client = DockerStorageUsage.CreateDaemonClient(32 * 1024 * 1024);
        var data = await client.GetByteArrayAsync("http://localhost/system/df?type=build-cache&verbose=true", timeout.Token);
        return Parse(data, DateTimeOffset.UtcNow);
    }

    private sealed record Item(string? ID, string? Type, bool? Shared, bool? InUse, long? Size,
        DateTimeOffset? CreatedAt, DateTimeOffset? LastUsedAt);
    private sealed record Summary(long? TotalCount, long? TotalSize, long? Reclaimable, Item[]? Items);
    private sealed record Usage(JsonElement BuildCacheUsage, Item[]? BuildCache);

    internal static ResourceCollectionResponse Parse(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        var usage = JsonSerializer.Deserialize<Usage>(data) ?? throw new InvalidDataException();
        var summary = DockerStorageUsage.CacheSummary(usage.BuildCacheUsage, usage.BuildCache, new Summary(0, 0, 0, []));
        var entries = summary switch
        {
            null => usage.BuildCache ?? throw new InvalidDataException(),
            { Items: { } items } => items,
            { TotalCount: 0, TotalSize: 0 } => Array.Empty<Item>(),
            _ => throw new InvalidDataException("Missing Docker cache entries.")
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = 0, shared = 0, active = 0;
        var count = new int[RetentionDays.Length];
        var sizes = new long[RetentionDays.Length];
        foreach (var item in entries)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ID) || !seen.Add(item.ID) ||
                item.Size is not >= 0 || !item.Shared.HasValue || !item.InUse.HasValue)
                throw new InvalidDataException("Incomplete Docker cache inventory.");
            total = checked(total + item.Size.Value);
            if (item.Shared.Value) shared += item.Size.Value;
            if (item.InUse.Value) active++;
            if (item.Shared.Value || item.InUse.Value || item.Type != "regular") continue;
            // When Docker has no last-use timestamp, age starts at creation.
            if (item.CreatedAt is not { } created || created.Year <= 1) continue;
            var last = item.LastUsedAt ?? created;
            if (last < created || last > now) continue;
            for (var index = 0; index < RetentionDays.Length; index++)
            {
                if (now - last < TimeSpan.FromDays(RetentionDays[index])) break;
                count[index]++;
                sizes[index] += item.Size.Value;
            }
        }
        if (summary != null && (summary.TotalCount != entries.Length || summary.TotalSize != total ||
            summary.Reclaimable < 0 || summary.Reclaimable > total))
            throw new InvalidDataException("Docker cache totals disagree with the entries.");

        var row = new ResourceSnapshot
        {
            ResourceId = "docker-usage:build-cache", DisplayName = "build-cache", ResourceType = "DockerUsage",
            State = "Complete", ProtectedResource = true
        };
        void Add(string key, long value) => row.Attributes[key] = value.ToString(CultureInfo.InvariantCulture);
        Add("count", entries.Length);
        Add("sizeBytes", total);
        Add("activeCount", active);
        Add("sharedBytes", shared);
        if (summary?.Reclaimable is { } reclaimable) Add("reclaimableBytes", reclaimable);
        for (var i = 0; i < RetentionDays.Length; i++)
        {
            var prefix = "idle" + RetentionDays[i].ToString(CultureInfo.InvariantCulture);
            Add(prefix + "Count", count[i]);
            Add(prefix + "Bytes", sizes[i]);
        }
        return new() { Resources = { row } };
    }
}
