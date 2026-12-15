using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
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
            "dependencies" or "ports" or "environment" or "inputTicket" or "inputKind") &&
            !(definition.SiteExample is not null && key is "cpus" or "memoryMb")) ||
            parameters.GetValueOrDefault("image") != definition.Image ||
            parameters.GetValueOrDefault("catalogAppId") != parameters.GetValueOrDefault("slug") ||
            parameters.GetValueOrDefault("templateVersion") != definition.Version ||
            !Slug().IsMatch(parameters.GetValueOrDefault("slug", "")) ||
            parameters.TryGetValue("autoupdate", out var autoUpdate) &&
                (!bool.TryParse(autoUpdate, out var enabled) || enabled))
            throw new InvalidOperationException("Bundled application identity or update policy does not match this release.");
        if (definition.SiteExample is not null)
        {
            _ = SiteExampleInstall.Parse(definition, parameters);
            return definition;
        }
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

    internal static BundledApplicationDefinition? InstalledDefinition(JsonElement manifest, string slug)
    {
        static string? Text(JsonElement source, string key) => source.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var definition = BundledApplications.ForTemplate(Text(manifest, "templateId"));
        if (definition is null)
        {
            if (manifest.TryGetProperty("bundledApplicationId", out var marker) && marker.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("The installed bundled application identity is incomplete.");
            return null;
        }
        if (Text(manifest, "slug") != slug || Text(manifest, "image") != definition.Image ||
            Text(manifest, "bundledApplicationId") != definition.Id || Text(manifest, "templateVersion") != definition.Version ||
            !manifest.TryGetProperty("autoUpdate", out var automatic) || automatic.ValueKind != JsonValueKind.False)
            throw new InvalidOperationException("The installed bundled application does not match this release; an explicit version migration is required.");
        return definition;
    }

    internal static void ValidateManualLifecycle(IReadOnlyDictionary<string, string> parameters)
    {
        if (parameters.TryGetValue("automatic", out var value) &&
            (!bool.TryParse(value, out var automatic) || automatic))
            throw new InvalidOperationException("Bundled applications require an explicitly confirmed manual action.");
    }

    internal static void ValidateInstalledModel(JsonObject model, string slug, BundledApplicationDefinition definition)
    {
        if (definition.SiteExample is not null)
        {
            SiteExampleInstall.ValidateModel(model, slug, definition);
            return;
        }
        var services = model["services"]?.AsObject();
        var app = services?["app"]?.AsObject();
        var mounts = app?["volumes"]?.AsArray();
        var data = mounts?.Where(item => item?["target"]?.ToString() == definition.DataTarget).ToArray();
        // Structured edits can give an existing named volume another Compose
        // key or declare it external. Its physical name and engine ownership,
        // not that local alias, identify the retained application data.
        var source = data?.Length == 1 ? data[0]?["source"]?.ToString() : null;
        var volume = source is null ? null : model["volumes"]?[source]?.AsObject();
        if (services is null || services.Count != 1 || app is null || volume is null || data is null || data.Length != 1 ||
            model["name"]?.ToString() != "whaledeck-app-" + slug ||
            app["image"]?.ToString() != definition.Image || app["user"]?.ToString() != "1000:1000" ||
            app["read_only"]?.GetValue<bool>() != true || app.ContainsKey("build") ||
            volume["name"]?.ToString() != VolumeName(slug) ||
            volume["driver"]?.ToString() is { } driver && driver != "local" ||
            volume["driver_opts"]?.AsObject().Count > 0 ||
            data[0]?["type"]?.ToString() != "volume" ||
            data[0]?["read_only"]?.GetValue<bool>() == true)
            throw new InvalidOperationException("The bundled application configuration no longer uses its exact image and retained data volume.");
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
