using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class RequiredResourceRegistryTests
{
    private static IConfiguration Configuration(string path, bool required = true) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:ResourceRegistryFile"] = path,
            ["Agent:RequireResourceRegistry"] = required.ToString()
        }).Build();

    [Fact]
    public void InstalledRegistryCannotFallBackToLegacyWhenMissing()
    {
        var path = Path.Combine(Path.GetTempPath(), "private-resource-" + Guid.NewGuid().ToString("N"));
        var error = Assert.Throws<InvalidOperationException>(() => new ResourceRegistry(Configuration(path)));
        Assert.DoesNotContain(path, error.Message, StringComparison.Ordinal);
        Assert.Equal("/data/WhaleDeck/apps", new ResourceRegistry(Configuration(path, false)).Require("whaledeck.apps", "install").Path);
    }

    [Fact]
    public void MalformedOversizeAndDeniedResourcesFailWithoutPrivateDetails()
    {
        var path = Path.Combine(Path.GetTempPath(), "private-resource-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var value in new[] { "INVALID_PRIVATE_TEST_TEXT", new string(' ', 65537) })
            {
                File.WriteAllText(path, value);
                var error = Assert.Throws<InvalidOperationException>(() => new ResourceRegistry(Configuration(path)));
                Assert.DoesNotContain(path, error.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("INVALID_PRIVATE_TEST_TEXT", error.Message, StringComparison.Ordinal);
            }
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(path, UnixFileMode.None);
                Assert.Throws<InvalidOperationException>(() => new ResourceRegistry(Configuration(path)));
            }
        }
        finally
        {
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Delete(path);
        }
    }

    [Fact]
    public void RequiredRegistryPreservesItsRegisteredApplicationRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "private-resource-" + Guid.NewGuid().ToString("N"));
        var resource = new RegisteredResource("whaledeck.apps", "ManagedDirectory", "whaledeck-apps", "Managed", "/srv/wd-managed/data/apps", ["install"]);
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { resource }));
            var actual = new ResourceRegistry(Configuration(path)).Require("whaledeck.apps", "install");
            Assert.Equal(resource.Path, actual.Path);
            Assert.Equal(resource.Type, actual.Type);
            Assert.Equal(resource.AllowedActions, actual.AllowedActions);
        }
        finally { File.Delete(path); }
    }
}
