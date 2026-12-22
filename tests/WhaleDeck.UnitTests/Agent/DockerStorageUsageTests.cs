using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class DockerStorageUsageTests
{
    [Fact]
    public void SummaryDoesNotAddSharedBytesOrExposeMetadata()
    {
        var result = DockerStorageUsage.Parse("""
            {"ImageUsage":{"TotalCount":3,"TotalSize":120,"ActiveCount":1,"Reclaimable":45},
             "BuildCacheUsage":{"TotalCount":2,"TotalSize":80,"Reclaimable":30},
             "Images":[{"Labels":{"private":"hidden"}}],
             "BuildCache":[{"Size":50,"Shared":true,"Description":"hidden"},{"Size":30,"Shared":false}]}
            """u8);
        Assert.Equal(2, result.Resources.Count);
        Assert.Equal("120", result.Resources[0].Attributes["sizeBytes"]);
        Assert.Equal("3", result.Resources[0].Attributes["count"]);
        Assert.Equal("1", result.Resources[0].Attributes["activeCount"]);
        Assert.Equal("80", result.Resources[1].Attributes["sizeBytes"]);
        Assert.Equal("50", result.Resources[1].Attributes["sharedBytes"]);
        Assert.Equal("30", result.Resources[1].Attributes["reclaimableBytes"]);
        Assert.DoesNotContain("hidden", result.ToString());
    }

    [Fact]
    public void LegacyResponseDoesNotInventReclaimableUsage()
    {
        var rows = DockerStorageUsage.Parse("""
            {"LayersSize":50,"Images":[{"Size":50},{"Size":50}],"BuildCache":[{"Size":6},{"Size":4}]}
            """u8).Resources;
        Assert.Equal("50", rows[0].Attributes["sizeBytes"]);
        Assert.Equal("10", rows[1].Attributes["sizeBytes"]);
        Assert.False(rows[1].Attributes.ContainsKey("sharedBytes"));
        Assert.All(rows, row => Assert.False(row.Attributes.ContainsKey("reclaimableBytes")));
        var missing = DockerStorageUsage.Parse("""{"BuildCache":[null],"Images":null}"""u8);
        Assert.All(missing.Resources, row => Assert.Equal("Unavailable", row.State));
    }

    [Fact]
    public async Task ConcurrentRequestsShareScanAndCancellationOnlyStopsOneReader()
    {
        var calls = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var usage = new DockerStorageUsage(async () =>
        {
            Interlocked.Increment(ref calls);
            await completed.Task;
            return DockerStorageUsage.Parse("""{"Images":[],"LayersSize":0,"BuildCache":[]}"""u8);
        });
        using var cancel = new CancellationTokenSource();
        var first = usage.ReadAsync(cancel.Token);
        var second = usage.ReadAsync(default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        completed.SetResult();
        var result = await second;
        result.Resources.Clear();
        Assert.Equal(2, (await usage.ReadAsync(default)).Resources.Count);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LiveDaemonReportsAggregateSizesWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_DOCKER_USAGE") != "1") return;
        var rows = (await DockerStorageUsage.QueryAsync()).Resources;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal("Complete", row.State);
            Assert.True(row.ProtectedResource);
            Assert.True(row.Attributes.ContainsKey("sizeBytes"));
            Assert.True(row.Attributes.ContainsKey("count"));
        });
    }
}
