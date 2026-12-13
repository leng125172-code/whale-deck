using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Sites;

[SupportedOSPlatform("linux")]
internal static class InstalledWebsiteRegistrationProbe
{
    internal static int Check(string fixture)
    {
        IConfiguration Configuration(string profile, string resources = "site-resources.json") =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:WebsiteRuntimeRegistrationFile"] = Path.Combine(fixture, "metadata", profile),
                ["Agent:ResourceRegistryFile"] = Path.Combine(fixture, "metadata", resources),
                ["Agent:FileRootRegistryFile"] = Path.Combine(fixture, "metadata", "file-roots.json"),
                ["Agent:ManagedPathsFile"] = Path.Combine(fixture, "metadata", "managed-paths.json"),
                ["Agent:WebsiteStateDirectory"] = Path.Combine(fixture, "state")
            }).Build();
        if (WebsiteRuntimeRegistration.Load(Configuration("absent.json")) is not null ||
            WebsiteRuntimeRegistration.Load(Configuration("site-disabled.json")) is not null)
            throw new InvalidOperationException("Absent and disabled registrations must remain unavailable.");
        using var first = WebsiteRuntimeRegistration.Load(Configuration("site-runtime.json"))
            ?? throw new InvalidOperationException("Actual root-owned installed registration was refused.");
        using var replay = WebsiteRuntimeRegistration.Load(Configuration("site-runtime.json"))
            ?? throw new InvalidOperationException("Actual root-owned registration could not be reopened.");
        var denied = 0;
        foreach (var name in new[] { "schema", "enabled", "extra", "missing", "image", "operation", "user", "listener",
            "protected", "empty", "budget", "duplicate", "invalid-json", "wrong-owner", "writable", "alias" })
        {
            try { using var invalid = WebsiteRuntimeRegistration.Load(Configuration("site-" + name + ".json")); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            { denied++; continue; }
            throw new InvalidOperationException("Installed registration did not refuse: " + name);
        }
        foreach (var resource in new[] { "site-null-resources.json", "site-duplicate-resources.json", "site-wrong-state-resources.json", "site-no-publish-resources.json" })
        {
            try { using var invalid = WebsiteRuntimeRegistration.Load(Configuration("site-runtime.json", resource)); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
            { denied++; continue; }
            throw new InvalidOperationException("Installed resource registration did not refuse: " + resource);
        }
        if (Directory.Exists(Path.Combine(fixture, "state")))
            throw new InvalidOperationException("Loading installation policy must not provision runtime state.");
        return denied;
    }
}
