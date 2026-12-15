using System.Reflection;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.UnitTests.Agent;

public sealed class SiteExampleInstallTests
{
    private static Dictionary<string, string> Parameters(BundledApplicationDefinition definition) => new()
    {
        ["slug"] = "qa-example", ["catalogAppId"] = "qa-example",
        ["templateId"] = definition.TemplateId, ["templateVersion"] = definition.Version,
        ["image"] = definition.Image, ["autoupdate"] = "false"
    };

    [Theory]
    [InlineData("dotnet", "10.0.13", 18771)]
    [InlineData("node", "24.15.0", 18772)]
    [InlineData("python", "3.12.16", 18773)]
    public void InheritsImageStartupAndHealthWithoutPurchaseData(string name, string version, int port)
    {
        var item = BundledApplications.ForTemplate("bundled-packing-" + name)!;
        Assert.Equal(version, item.Version);
        Assert.Null(item.DataTarget);
        var input = Parameters(item);
        Assert.Same(item, BundledApplicationInstall.Definition(input));
        var method = typeof(ManagedActionExecutor).GetMethod("BuildApplicationCompose", BindingFlags.Static | BindingFlags.NonPublic)!;
        var yaml = Assert.IsType<string>(method.Invoke(null, [input["slug"], input["image"], input]));
        Assert.Contains($"127.0.0.1:{port}:8080/tcp", yaml);
        Assert.Contains("cpus: 0.5", yaml);
        Assert.Contains("mem_limit: 192m", yaml);
        Assert.Contains("pids_limit: 64", yaml);
        Assert.Contains("read_only: true", yaml);
        Assert.Contains("pull_policy: never", yaml);
        Assert.DoesNotContain("volumes:", yaml);
        Assert.DoesNotContain("command:", yaml);
        Assert.DoesNotContain("entrypoint:", yaml);
        Assert.DoesNotContain("healthcheck:", yaml);
        Assert.DoesNotContain("18766", yaml);
    }

    [Theory]
    [InlineData("ports", "127.0.0.1:8090:18766")]
    [InlineData("ports", "127.0.0.1:8080:8080")]
    [InlineData("ports", "127.0.0.1:65536:8080")]
    [InlineData("ports", "127.0.0.1:7777:8080/udp")]
    [InlineData("ports", "0.0.0.0:7777:8080")]
    [InlineData("ports", "127.0.0.1:7777:8080,127.0.0.1:7778:8080")]
    [InlineData("ports", "")]
    [InlineData("cpus", "0")]
    [InlineData("cpus", "4.25")]
    [InlineData("cpus", "1.1")]
    [InlineData("cpus", "0,25")]
    [InlineData("memoryMb", "127")]
    [InlineData("memoryMb", "4097")]
    [InlineData("environment", "BOX_CAPACITY=0")]
    [InlineData("environment", "BOX_CAPACITY=1\nBOX_CAPACITY=3")]
    [InlineData("environment", "OTHER=abc")]
    [InlineData("environment", "BOX_CAPACITY=1000000")]
    [InlineData("command", "other")]
    [InlineData("entrypoint", "other")]
    [InlineData("templateVersion", "other")]
    [InlineData("autoupdate", "true")]
    [InlineData("image", "other:latest")]
    public void RefusesUnapprovedOptions(string key, string value)
    {
        var input = Parameters(BundledApplications.ForTemplate("bundled-packing-node")!);
        input[key] = value;
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.Definition(input));
    }

    [Fact]
    public void ResourcesAndPortsCannotBeTransferredToOtherTemplates()
    {
        var input = Parameters(BundledApplications.Purchase);
        input["cpus"] = "0.5";
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.Definition(input));
        var example = Parameters(BundledApplications.ForTemplate("bundled-packing-node")!);
        example["image"] = BundledApplications.ForTemplate("bundled-packing-python")!.Image;
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.Definition(example));
    }

    [Theory]
    [InlineData("BOX_CAPACITY=1")]
    [InlineData("BOX_CAPACITY=999999\r\n")]
    [InlineData("BOX_CAPACITY=\"25\"\n")]
    public void SupportsInstallationAndStructuredEditSyntax(string environment)
    {
        var item = BundledApplications.ForTemplate("bundled-packing-dotnet")!;
        var input = Parameters(item);
        input["environment"] = environment;
        input["memoryMb"] = "128";
        input["cpus"] = "0.25";
        Assert.Same(item, BundledApplicationInstall.Definition(input));
    }
}
