using Microsoft.Extensions.Configuration;
using WhaleDeck.MaintenanceHost;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class MaintenanceInstanceConfigurationTests
{
    [Fact]
    public void GeneratedInstanceAddressesReplaceLegacyDefaultsAndExplicitArgumentsKeepPrecedence()
    {
        var directory = Directory.CreateTempSubdirectory("whaledeck-maintenance-addresses-");
        try
        {
            var path = Path.Combine(directory.FullName, "instance-addresses.json");
            File.WriteAllText(path, """
                {"schemaVersion":1,"Maintenance":{"Oidc":{
                  "InternalIssuer":"http://10.32.4.7:8081/application/o/whaledeck-internal/",
                  "ExternalIssuer":"http://10.32.4.8:8081/application/o/whaledeck-external/"}}}
                """);
            using var configuration = new ConfigurationManager();
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Maintenance:InstanceAddressesPath"] = path,
                ["Maintenance:Oidc:InternalIssuer"] = "legacy-default"
            });
            MaintenanceInstanceConfiguration.AddInstanceAddresses(configuration,
                ["--Maintenance:Oidc:ExternalIssuer", "https://identity.example.test/application/o/whaledeck-external/"]);
            Assert.Equal("http://10.32.4.7:8081/application/o/whaledeck-internal/", configuration["Maintenance:Oidc:InternalIssuer"]);
            Assert.Equal("https://identity.example.test/application/o/whaledeck-external/", configuration["Maintenance:Oidc:ExternalIssuer"]);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ExistingInstallationWithoutGeneratedFileRetainsItsSettings()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Maintenance:InstanceAddressesPath"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "not-installed.json"),
            ["Maintenance:Oidc:InternalIssuer"] = "http://existing.example.test:8081/application/o/whaledeck-internal/"
        });
        MaintenanceInstanceConfiguration.AddInstanceAddresses(configuration, []);
        Assert.Equal("http://existing.example.test:8081/application/o/whaledeck-internal/", configuration["Maintenance:Oidc:InternalIssuer"]);
    }
}
