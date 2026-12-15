using Docker.DotNet.Models;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.UnitTests.Agent;

public sealed class SiteExampleObservationTests
{
    private static readonly BundledApplicationDefinition Definition = BundledApplications.ForTemplate("bundled-packing-node")!;
    private static readonly SiteExampleInstall Saved = new(18772, 0.5m, 192);
    private static readonly ContainerListResponse Member = new() { ID = "test-id" };

    private static ContainerInspectResponse Container() => new()
    {
        ID = Member.ID, Name = "/whaledeck-app-sample",
        State = new() { Running = true, Health = new() { Status = "healthy" } },
        Config = new()
        {
            Image = Definition.Image, Env = ["BOX_CAPACITY=876543", "PRIVATE_VALUE=never-display-this"],
            Labels = new Dictionary<string, string>
            {
                ["com.docker.compose.project"] = "whaledeck-app-sample", ["com.docker.compose.service"] = "app",
                ["io.whaledeck.resource-id"] = "application.sample"
            }
        },
        HostConfig = new() { Memory = 192 * 1024 * 1024, NanoCPUs = 500_000_000 },
        NetworkSettings = new()
        {
            Ports = new Dictionary<string, IList<PortBinding>>
            {
                ["8080/tcp"] = [new() { HostIP = "127.0.0.1", HostPort = "18772" }]
            }
        }
    };

    [Theory]
    [InlineData("BOX_CAPACITY=876543\n", true)]
    [InlineData("BOX_CAPACITY=\"876543\"\r\n", true)]
    [InlineData("BOX_CAPACITY=876542", false)]
    [InlineData("", false)]
    public void OnlyTheComparisonLeavesTheHost(string stored, bool matches)
    {
        var result = Saved.Describe(Definition, "sample", stored, [Member], Container());
        Assert.Equal("Healthy", result.State);
        Assert.Equal(18772, result.Running.HostPort);
        Assert.Equal(0.5, result.Running.Cpus);
        Assert.Equal(192, result.Running.MemoryMb);
        Assert.Equal(matches, result.Running.MatchesSaved);
        var json = Google.Protobuf.JsonFormatter.Default.Format(result);
        foreach (var secret in new[] { "BOX_CAPACITY", "876543", "876542", "PRIVATE_VALUE", "never-display-this" })
            Assert.DoesNotContain(secret, json);
    }

    [Theory]
    [InlineData("other-id")]
    [InlineData("other-project")]
    [InlineData("other-service")]
    [InlineData("other-image")]
    [InlineData("wrong-label")]
    [InlineData("extra-container")]
    public void UnmatchedIdentityDoesNotReportAnotherServicesSettings(string mutation)
    {
        var container = Container();
        ContainerListResponse[] members = [Member];
        switch (mutation)
        {
            case "other-id": container.ID = "other"; break;
            case "other-project": container.Config.Labels["com.docker.compose.project"] = "other"; break;
            case "other-service": container.Config.Labels["com.docker.compose.service"] = "other"; break;
            case "other-image": container.Config.Image = BundledApplications.Purchase.Image; break;
            case "wrong-label": container.Config.Labels["io.whaledeck.resource-id"] = "application.other"; break;
            case "extra-container": members = [Member, new() { ID = "another" }]; break;
        }
        var result = Saved.Describe(Definition, "sample", "", members, container);
        Assert.Equal("Unknown", result.State);
        Assert.Null(result.Running);
    }

    [Fact]
    public void MissingAndStoppedAreNotRunning()
    {
        var missing = Saved.Describe(Definition, "sample", "", [], null);
        Assert.Equal("Missing", missing.State);
        Assert.Null(missing.Running);
        var container = Container();
        container.State.Running = false;
        var stopped = Saved.Describe(Definition, "sample", "", [Member], container);
        Assert.Equal("Stopped", stopped.State);
        Assert.Null(stopped.Running);
    }
}
