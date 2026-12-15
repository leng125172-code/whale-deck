using System.Text.Json.Nodes;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ApplicationConfigurationMemoryTests
{
    [Theory]
    [InlineData("192m", 201326592)]
    [InlineData("384MB", 402653184)]
    [InlineData("2g", 2147483648)]
    [InlineData("1.5g", 1610612736)]
    [InlineData("0.5GB", 536870912)]
    [InlineData("512MiB", 536870912)]
    [InlineData("524288k", 536870912)]
    [InlineData("32K", 32768)]
    [InlineData("1024b", 1024)]
    [InlineData("2gb", 2147483648)]
    [InlineData("1048575", 1048575)]
    [InlineData("0", 0)]
    [InlineData("1.3m", 1363148)]
    [InlineData("2.5MB", 2621440)]
    [InlineData("2G", 2147483648)]
    [InlineData("1t", 1099511627776)]
    [InlineData(null, 0)]
    public void ReadsComposeSizes(string? literal, long bytes) => Assert.Equal(bytes, ComposeMemory.Bytes(literal));

    [Theory]
    [InlineData("${UNSET}")]
    [InlineData("bad")]
    [InlineData("1.2.3M")]
    [InlineData("1,25GiB")]
    [InlineData("-1")]
    [InlineData("9223372036854775808")]
    [InlineData("79228162514264337593543950335g")]
    public void DoesNotTreatUnknownLimitsAsUnlimited(string text) => Assert.Null(ComposeMemory.Bytes(text));

    [Theory]
    [InlineData("192m", 192, false, false)]
    [InlineData("0.5GB", 512, false, false)]
    [InlineData("128k", 1, true, false)]
    [InlineData("2.5MB", 3, true, false)]
    [InlineData("${LIMIT}", 0, false, true)]
    [InlineData(null, 0, false, false)]
    public void SnapshotsShowTheUnitAndFlagUnresolvedOrPartialMiB(string? input, long mib, bool rounded, bool unresolved)
    {
        var service = new JsonObject { ["deploy"] = new JsonObject { ["resources"] =
            new JsonObject { ["limits"] = new JsonObject { ["memory"] = input } } } };
        var model = new JsonObject { ["services"] = new JsonObject { ["demo"] = service } };
        var response = ApplicationConfigurationManager.Describe(model, new JsonObject(), "", "application:sample",
            new string('b', 64), "/sample", []);
        Assert.Equal(mib, response.Services.Single().MemoryMb);
        Assert.Equal(rounded, response.Services.Single().MemoryLimitRounded);
        Assert.Equal(unresolved, response.Services.Single().MemoryLimitUnresolved);
        Assert.Null(response.SiteExample);
        Assert.DoesNotContain("LIMIT", Google.Protobuf.JsonFormatter.Default.Format(response));
    }
}
