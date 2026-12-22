using System.Globalization;
using System.Text.Json;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class DockerBuildCacheTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static object Entry(string id, int days, bool shared = false, bool active = false, string type = "regular") =>
        new { ID = id, Size = 10, Shared = shared, InUse = active, Type = type,
            CreatedAt = Now.AddDays(-120), LastUsedAt = Now.AddDays(-days), Description = "private" };

    [Fact]
    public void OnlyCountsPrivateIdleRegularEntriesAndDoesNotExposeBuildInstructions()
    {
        object[] entries = [
            Entry("recent", 2), Entry("three", 3), Entry("week", 7), Entry("month", 30),
            Entry("shared", 90, shared: true), Entry("busy", 90, active: true),
            Entry("cachemount", 90, type: "exec.cachemount"), Entry("future", -1),
            Entry("out-of-order", 130),
            new { ID = "never", Size = 10, Shared = false, InUse = false, Type = "regular", CreatedAt = Now.AddDays(-90) }
        ];
        var json = JsonSerializer.SerializeToUtf8Bytes(new { BuildCacheUsage = new
            { TotalCount = 10, TotalSize = 100, Reclaimable = 80, Items = entries } });
        var row = Assert.Single(DockerBuildCache.Parse(json, Now).Resources);
        Assert.Equal("10", row.Attributes["count"]);
        Assert.Equal("1", row.Attributes["activeCount"]);
        Assert.Equal("10", row.Attributes["sharedBytes"]);
        Assert.Equal("80", row.Attributes["reclaimableBytes"]);
        Assert.Equal("4", row.Attributes["idle3Count"]);
        Assert.Equal("30", row.Attributes["idle7Bytes"]);
        Assert.Equal("20", row.Attributes["idle30Bytes"]);
        Assert.Equal("10", row.Attributes["idle90Bytes"]);
        Assert.DoesNotContain("private", row.ToString());
        Assert.DoesNotContain("never", row.ToString());
        var legacy = DockerBuildCache.Parse(JsonSerializer.SerializeToUtf8Bytes(new { BuildCache = entries }), Now);
        Assert.False(legacy.Resources[0].Attributes.ContainsKey("reclaimableBytes"));
        Assert.Equal("4", legacy.Resources[0].Attributes["idle3Count"]);
    }

    [Fact]
    public void FreshDockerOmitsAllZeroCountersOnBothPages()
    {
        var json = """{"BuildCacheUsage":{}}"""u8;
        var row = DockerStorageUsage.Parse(json).Resources[1];
        var cache = DockerBuildCache.Parse(json, Now).Resources.Single();
        foreach (var result in new[] { row, cache })
        {
            Assert.Equal("Complete", result.State);
            Assert.Equal("0", result.Attributes["count"]);
            Assert.Equal("0", result.Attributes["sizeBytes"]);
        }
        Assert.Equal("Unavailable", DockerStorageUsage.Parse("{}"u8).Resources[1].State);
    }

    [Theory]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":0,"TotalSize":0,"Items":null}}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":0,"TotalSize":0}}""")]
    [InlineData("""{"BuildCache":[]}""")]
    public void EmptyCacheReportsZeroInsteadOfAnUnavailableScan(string json)
    {
        var row = Assert.Single(DockerBuildCache.Parse(System.Text.Encoding.UTF8.GetBytes(json), Now).Resources);
        Assert.Equal("Complete", row.State);
        Assert.Equal("0", row.Attributes["count"]);
        Assert.Equal("0", row.Attributes["sizeBytes"]);
        Assert.Equal("0", row.Attributes["idle7Bytes"]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"BuildCacheUsage":{"unknown":0}}""")]
    [InlineData("""{"BuildCacheUsage":{},"BuildCache":[{"ID":"x","Size":1}]}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":0}}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":0,"TotalSize":0,"Reclaimable":1}}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":1,"TotalSize":1},"BuildCache":[{"ID":"x","Size":1,"Shared":false,"InUse":false}]}""")]
    [InlineData("""{"BuildCache":[null]}""")]
    [InlineData("""{"BuildCache":[{"ID":"x","Size":1,"Shared":false}]}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":0,"TotalSize":1,"Items":[]}}""")]
    [InlineData("""{"BuildCacheUsage":{"TotalCount":1,"TotalSize":0,"Items":[]}}""")]
    public void RejectsPartialOrInconsistentScans(string json)
    {
        Assert.Throws<InvalidDataException>(() => DockerBuildCache.Parse(System.Text.Encoding.UTF8.GetBytes(json), Now));
    }

    [Fact]
    public void DuplicateIdsDoNotInflateTheEstimate()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { BuildCache = new[] { Entry("a", 3), Entry("a", 3) } });
        Assert.Throws<InvalidDataException>(() => DockerBuildCache.Parse(json, Now));
    }

    [Fact]
    public async Task LiveCacheWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_DOCKER_USAGE") != "1") return;
        var row = Assert.Single((await DockerBuildCache.QueryAsync()).Resources);
        long Value(string key) => long.Parse(row.Attributes[key], CultureInfo.InvariantCulture);
        var max = Value("sizeBytes") - Value("sharedBytes");
        var count = Value("count") - Value("activeCount");
        foreach (var age in new[] { "3", "7", "30", "90" })
        {
            Assert.InRange(Value("idle" + age + "Bytes"), 0, max);
            Assert.InRange(Value("idle" + age + "Count"), 0, count);
            max = Value("idle" + age + "Bytes");
            count = Value("idle" + age + "Count");
        }
    }
}
