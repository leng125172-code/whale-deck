using System.Reflection;
using System.Runtime.InteropServices;
using Docker.DotNet.Models;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.UnitTests.Agent;

public sealed class BundledApplicationInstallTests
{
    internal static Dictionary<string, string> Parameters() => new()
    {
        ["slug"] = "purchase-team", ["catalogAppId"] = "purchase-team",
        ["templateId"] = BundledApplications.PurchaseTemplateId, ["templateVersion"] = "1",
        ["image"] = BundledApplications.Purchase.Image, ["autoupdate"] = "false"
    };

    [Theory]
    [InlineData("image", "alpine:latest")]
    [InlineData("templateId", "bundled-unknown")]
    [InlineData("templateVersion", "2")]
    [InlineData("catalogAppId", "other")]
    [InlineData("slug", "../other")]
    [InlineData("slug", "purchase\n")]
    [InlineData("autoupdate", "true")]
    [InlineData("autoupdate", "not-a-boolean")]
    [InlineData("volumes", "/var/run/docker.sock")]
    [InlineData("ports", "0.0.0.0:8088:80")]
    [InlineData("ports", "127.0.0.1:65536:18766")]
    [InlineData("ports", "127.0.0.1:8088:18766/udp")]
    [InlineData("ports", ",")]
    [InlineData("ports", "127.0.0.1:18766:18766/tcp,")]
    [InlineData("ports", "127.0.0.1:01876:18766/tcp")]
    public void ForgedTemplateAndUnsafeInstallOptionsAreRefused(string key, string value)
    {
        var parameters = Parameters(); parameters[key] = value;
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.Definition(parameters));
    }

    [Fact]
    public void DefaultVolumeAndImageRemainFixedWhenInstanceNameOrPublishedPortChanges()
    {
        var parameters = Parameters(); parameters["ports"] = "127.0.0.1:28888:18766/tcp";
        Assert.Equal(BundledApplications.Purchase, BundledApplicationInstall.Definition(parameters));
        var method = typeof(ManagedActionExecutor).GetMethod("BuildApplicationCompose", BindingFlags.Static | BindingFlags.NonPublic)!;
        var yaml = Assert.IsType<string>(method.Invoke(null, [parameters["slug"], parameters["image"], parameters]));
        Assert.Contains("read_only: true", yaml);
        Assert.Contains("1000:1000", yaml);
        Assert.Contains("no-new-privileges:true", yaml);
        Assert.Contains("cap_drop:", yaml);
        Assert.Contains("whaledeck-app-purchase-team-data", yaml);
        Assert.Contains("/var/lib/purchase-list-generator", yaml);
        Assert.Contains("127.0.0.1:28888:18766/tcp", yaml);
        Assert.Contains("pull_policy: never", yaml);
        Assert.DoesNotContain("type: bind", yaml);
        Assert.DoesNotContain("/var/run/docker.sock", yaml);
        Assert.DoesNotContain("entrypoint:", yaml);
    }

    [Fact]
    public void BlankPortMappingDoesNotPublishAHostPort()
    {
        var parameters = Parameters(); parameters["ports"] = "";
        var method = typeof(ManagedActionExecutor).GetMethod("BuildApplicationCompose", BindingFlags.Static | BindingFlags.NonPublic)!;
        var yaml = Assert.IsType<string>(method.Invoke(null, [parameters["slug"], parameters["image"], parameters]));
        Assert.DoesNotContain("    ports:", yaml);
        Assert.Contains("healthcheck:", yaml);
    }

    [Fact]
    public async Task ForgedBundledIdentityIsRejectedBeforeCreatingTheInstanceDirectoryOrUsingDocker()
    {
        var root = Path.Combine(Path.GetTempPath(), "whaledeck-bundled-denial-" + Guid.NewGuid().ToString("N"), "apps");
        var resource = new RegisteredResource("whaledeck.apps", "ManagedDirectory", "whaledeck-apps", "Managed", root);
        var parameters = Parameters(); parameters["image"] = "other:latest";
        var executor = new ManagedActionExecutor(null!, null!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync("Compose", resource, "install", parameters, default));
        Assert.False(Directory.Exists(Path.GetDirectoryName(root)));
    }

    [Theory]
    [InlineData("foreign-label")]
    [InlineData("bind-options")]
    [InlineData("external-driver")]
    [InlineData("foreign-name")]
    [InlineData("foreign-volume-role")]
    public void AVolumeNameAloneNeverAuthorizesItsData(string mutation)
    {
        var volume = Volume();
        switch (mutation)
        {
            case "foreign-label": volume.Labels["com.docker.compose.project"] = "other"; break;
            case "bind-options": volume.Options = new Dictionary<string, string> { ["device"] = "/" }; break;
            case "external-driver": volume.Driver = "nfs"; break;
            case "foreign-name": volume.Name = "other"; break;
            case "foreign-volume-role": volume.Labels["com.docker.compose.volume"] = "other"; break;
        }
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.ValidateVolume(volume, "purchase-team"));
    }

    [Fact]
    public void AnOwnedLocalVolumeWithoutDriverOptionsCanBeReused() =>
        BundledApplicationInstall.ValidateVolume(Volume(), "purchase-team");

    [Theory]
    [InlineData("amd64", Architecture.X64, true)]
    [InlineData("arm64", Architecture.Arm64, true)]
    [InlineData("amd64", Architecture.Arm64, false)]
    [InlineData("arm64", Architecture.X64, false)]
    [InlineData("unknown", Architecture.X64, false)]
    public void ArchitectureCompatibilityDoesNotAssumeEmulation(string image, Architecture host, bool expected) =>
        Assert.Equal(expected, NativeImagePlatform.MatchesLinux(image, host));

    private static VolumeResponse Volume() => new()
    {
        Name = "whaledeck-app-purchase-team-data", Driver = "local",
        Labels = new Dictionary<string, string>
        {
            ["com.docker.compose.project"] = "whaledeck-app-purchase-team",
            ["com.docker.compose.volume"] = "data"
        }
    };
}
