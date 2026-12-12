using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal static partial class BundledApplicationInstall
{
    internal static BundledApplicationDefinition? Definition(IReadOnlyDictionary<string, string> parameters)
    {
        var definition = BundledApplications.ForTemplate(parameters.GetValueOrDefault("templateId"));
        if (definition is null) return null;
        if (parameters.Keys.Any(key => key is not ("slug" or "image" or "catalogAppId" or "templateId" or
            "templateVersion" or "displayName" or "autoupdate" or "versionRange" or "maintenanceWindow" or
            "dependencies" or "ports" or "environment" or "inputTicket" or "inputKind")) ||
            parameters.GetValueOrDefault("image") != definition.Image ||
            parameters.GetValueOrDefault("catalogAppId") != parameters.GetValueOrDefault("slug") ||
            parameters.GetValueOrDefault("templateVersion") != definition.Version ||
            !Slug().IsMatch(parameters.GetValueOrDefault("slug", "")) ||
            parameters.TryGetValue("autoupdate", out var autoUpdate) &&
                (!bool.TryParse(autoUpdate, out var enabled) || enabled))
            throw new InvalidOperationException("Bundled application identity or update policy does not match this release.");
        var ports = parameters.GetValueOrDefault("ports", definition.DefaultPorts);
        var entries = string.IsNullOrWhiteSpace(ports) ? [] : ports.Split(',', StringSplitOptions.TrimEntries);
        if (entries.Length > 16 || entries.Any(port => !Port().IsMatch(port) ||
                !int.TryParse(port.Split(':')[1], out var hostPort) || hostPort is < 1 or > 65535))
            throw new InvalidOperationException("This bundled application publishes TCP port 18766 only.");
        return definition;
    }

    internal static string VolumeName(string slug)
    {
        if (!Slug().IsMatch(slug)) throw new InvalidOperationException("Invalid bundled application identifier.");
        return "whaledeck-app-" + slug + "-data";
    }

    internal static void ValidateVolume(VolumeResponse volume, string slug)
    {
        var project = volume.Labels is not null && volume.Labels.TryGetValue("com.docker.compose.project", out var owner) ? owner : null;
        var role = volume.Labels is not null && volume.Labels.TryGetValue("com.docker.compose.volume", out var name) ? name : null;
        if (volume.Name != VolumeName(slug) || volume.Driver != "local" || volume.Options is { Count: > 0 } ||
            project != "whaledeck-app-" + slug || role != "data")
            throw new InvalidOperationException("The application data volume is not owned by this application or uses external storage options.");
    }

    [GeneratedRegex("\\A[a-z0-9][a-z0-9_-]{0,63}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Slug();

    [GeneratedRegex("\\A(?:127\\.0\\.0\\.1|0\\.0\\.0\\.0):[1-9][0-9]{0,4}:18766(?:/tcp)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Port();
}
