using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class HostStorageTests
{
    [Theory]
    [InlineData("83", "8", "92")]
    [InlineData("0", "99", "0")]
    [InlineData("100", "0", "100")]
    [InlineData("null", "0", null)]
    [InlineData("0", "0", null)]
    [InlineData("-1", "5", null)]
    [InlineData("99", "2", null)]
    [InlineData("18446744073709551615", "1", null)]
    public void UsageExcludesReservedBlocks(string used, string available, string? expected)
    {
        var item = Assert.Single(HostGrpcService.ParseStorage($$"""
            {"blockdevices":[{"name":"volume","type":"lvm","mountpoints":[null,"/","/mirror"],
              "size":128,"fssize":"100","fsused":{{used}},"fsavail":"{{available}}"}]}
            """).Resources);
        Assert.Equal("/, /mirror", item.Attributes["mountPoints"]);
        Assert.Equal("128", item.Attributes["sizeBytes"]);
        Assert.Equal(expected, item.Attributes.GetValueOrDefault("usagePercent"));
        Assert.Equal(expected == null ? null : available, item.Attributes.GetValueOrDefault("availableBytes"));
    }

    [Fact]
    public void DirectMountShowsUsageAndSwapDoesNot()
    {
        var devices = HostGrpcService.ParseStorage("""
            {"blockdevices":[
              {"name":"sda","type":"disk","mountpoints":["/data"],"rota":true,"fssize":10,"fsused":2,"fsavail":8},
              {"name":"sdb","type":"part","mountpoints":["[SWAP]"],"fssize":10,"fsused":2,"fsavail":8},
              {"name":"sdc","type":"crypt","mountpoints":[null]},
              {"name":"md0","type":"raid1","mountpoints":["/backup"],"fssize":null}
            ]}
            """).Resources;
        Assert.Equal(4, devices.Count);
        Assert.Equal("20", devices[0].Attributes["usagePercent"]);
        Assert.Equal("true", devices[0].Attributes["rotational"]);
        Assert.All(devices.Skip(1), device => Assert.False(device.Attributes.ContainsKey("usagePercent")));
    }

    [Fact]
    public async Task LiveRootUsageMatchesDfWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_REAL_HOST_STORAGE") != "1") return;
        var runner = new BoundedProcessRunner();
        var inventory = await HostGrpcService.ReadStorageAsync(runner, CancellationToken.None);
        var root = Assert.Single(inventory.Resources, device => device.Attributes["mountPoints"].Split(", ").Contains("/"));
        var df = await runner.RunAsync("/usr/bin/df", ["-B1", "--output=size,pcent", "/"], null,
            TimeSpan.FromSeconds(10), "DF_FAILED", CancellationToken.None);
        var columns = df.StandardOutput.Trim().Split('\n')[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(columns[0], root.Attributes["filesystemSizeBytes"]);
        Assert.Equal(columns[1], root.Attributes["usagePercent"] + "%");
    }
}
