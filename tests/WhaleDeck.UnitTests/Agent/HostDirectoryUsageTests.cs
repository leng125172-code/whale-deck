using System.Globalization;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class HostDirectoryUsageTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wd-usage-");

    public void Dispose() => root.Delete(true);

    [Fact]
    public void CountsAllocatedBlocksWithoutFollowingLinksOrReturningFileNames()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = root.CreateSubdirectory("logs");
        using (var file = File.Create(Path.Join(folder.FullName, "private.log")))
        {
            file.SetLength(1L << 30);
            file.WriteByte(1);
            file.Flush(true);
        }
        Directory.CreateSymbolicLink(Path.Join(root.FullName, "cycle"), root.FullName);
        var rows = new HostDirectoryUsage(10, TimeSpan.FromSeconds(5), default).Scan(root.FullName).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Partial", rows[0].State);
        Assert.Equal("1", rows[0].Attributes["skipped"]);
        Assert.Equal(folder.FullName, rows[1].DisplayName);
        Assert.Equal(rows[0].Attributes["allocatedBytes"], rows[1].Attributes["allocatedBytes"]);
        Assert.InRange(long.Parse(rows[1].Attributes["allocatedBytes"], CultureInfo.InvariantCulture), 1, 1048576);
        Assert.All(rows, row => Assert.True(row.ProtectedResource));
        Assert.DoesNotContain("private.log", rows[0].ToString() + rows[1]);
        var link = Assert.Single(new HostDirectoryUsage(10, TimeSpan.FromSeconds(1), default).Scan(Path.Join(root.FullName, "cycle")));
        Assert.Equal("Unavailable", link.State);
        Assert.False(link.Attributes.ContainsKey("allocatedBytes"));
    }

    [Fact]
    public void LimitsWorkAndReturnedDirectories()
    {
        if (!OperatingSystem.IsLinux()) return;
        for (int i = 0; i < 20; i++) root.CreateSubdirectory($"d{i}");
        var rows = new HostDirectoryUsage(12, TimeSpan.FromSeconds(5), default).Scan(root.FullName).ToList();
        Assert.Equal(9, rows.Count);
        Assert.Equal("Limited", rows[0].State);
        Assert.Equal("12", rows[0].Attributes["entries"]);
        Assert.Equal("Limited", Assert.Single(new HostDirectoryUsage(100, TimeSpan.Zero, default).Scan(root.FullName)).State);
        Assert.Throws<OperationCanceledException>(() => new HostDirectoryUsage(10, TimeSpan.FromSeconds(1), new CancellationToken(true)).Scan(root.FullName).ToList());
    }

    [Fact]
    public async Task RealHostReturnsOnlyFixedSummariesAndChildren()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_REAL_HOST_STORAGE") != "1") return;
        var result = await HostDirectoryUsage.ScanAsync(default);
        var summaries = result.Resources.Where(row => row.ResourceType == "StorageRoot").ToList();
        Assert.Collection(summaries, row => Assert.Equal("/var/log", row.DisplayName), row => Assert.Equal("/var/cache", row.DisplayName));
        Assert.All(summaries, row => Assert.NotEqual("Unavailable", row.State));
        Assert.InRange(result.Resources.Count, 2, 18);
        Assert.All(result.Resources, row => Assert.True(row.Attributes.ContainsKey("allocatedBytes")));
    }
}
