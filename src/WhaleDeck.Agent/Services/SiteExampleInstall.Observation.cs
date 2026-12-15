using System.Globalization;
using Docker.DotNet.Models;
using SiteExampleConfiguration = WhaleDeck.Contracts.Agent.V1.SiteExampleConfiguration;
using SiteExampleRunningSettings = WhaleDeck.Contracts.Agent.V1.SiteExampleRunningSettings;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal sealed partial record SiteExampleInstall
{
    // Only return public resource settings. The stored and running environment values stay in the Agent.
    internal SiteExampleConfiguration Describe(BundledApplicationDefinition definition, string slug, string environment,
        ContainerListResponse[] members, ContainerInspectResponse? container)
    {
        var result = new SiteExampleConfiguration
        {
            Name = definition.Name, Version = definition.Version, HostPort = HostPort,
            State = members.Length == 0 ? "Missing" : "Unknown"
        };
        var project = "whaledeck-app-" + slug;
        if (members is not [var member] || container?.State is not { } state || container.ID != member.ID ||
            container.Name != "/" + project || container.Config?.Image != definition.Image ||
            container.Config.Labels is not { } labels ||
            !labels.TryGetValue("com.docker.compose.project", out var owner) || owner != project ||
            !labels.TryGetValue("com.docker.compose.service", out var service) || service != "app" ||
            !labels.TryGetValue("io.whaledeck.resource-id", out var resource) || resource != "application." + slug)
            return result;
        result.State = state switch
        {
            { Restarting: true } => "Restarting",
            { Dead: true } => "Unhealthy",
            { Paused: true } => "Paused",
            { Running: false } => "Stopped",
            { Health.Status: "healthy" } => "Healthy",
            { Health.Status: "starting" } => "Starting",
            { Health.Status: "unhealthy" } => "Unhealthy",
            _ => "Unknown"
        };
        if (!state.Running || state.Restarting || state.Paused || state.Dead ||
            container.NetworkSettings?.Ports is not { } bindings ||
            !bindings.TryGetValue("8080/tcp", out var ports) || ports is not [var binding] ||
            binding.HostIP != "127.0.0.1" ||
            !int.TryParse(binding.HostPort, NumberStyles.None, Invariant, out var activePort) || !AllowedPort(activePort) ||
            container.HostConfig is not { NanoCPUs: > 0, Memory: > 0 } config ||
            config.Memory % ComposeMemory.MiB != 0)
            return result;

        var cpus = config.NanoCPUs / 1_000_000_000m;
        var memory = config.Memory / ComposeMemory.MiB;
        var overrides = container.Config.Env?.Where(line => line.StartsWith("BOX_CAPACITY=", StringComparison.Ordinal)).ToArray();
        var capacityMatches = environment.Length == 0
            ? overrides is []
            : overrides is [var entry] && entry == environment.TrimEnd('\r', '\n').Replace("\"", "", StringComparison.Ordinal);
        result.Running = new SiteExampleRunningSettings
        {
            HostPort = activePort, Cpus = (double)cpus, MemoryMb = memory,
            MatchesSaved = HostPort == activePort && Cpus == cpus && MemoryMiB == memory && capacityMatches
        };
        return result;
    }
}
