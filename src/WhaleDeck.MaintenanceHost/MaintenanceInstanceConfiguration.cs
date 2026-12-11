namespace WhaleDeck.MaintenanceHost;

public static class MaintenanceInstanceConfiguration
{
    public static void AddInstanceAddresses(ConfigurationManager configuration, string[] arguments)
    {
        var path = configuration["Maintenance:InstanceAddressesPath"] ?? "/etc/whaledeck/instance-addresses.json";
        configuration.AddJsonFile(path, optional: true, reloadOnChange: false);
        // Preserve the standard precedence of explicit service environment and
        // command-line overrides over generated, non-secret instance metadata.
        configuration.AddEnvironmentVariables();
        if (arguments.Length > 0) configuration.AddCommandLine(arguments);
    }
}
