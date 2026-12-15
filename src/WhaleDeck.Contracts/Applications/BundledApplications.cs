using System.Text.Json;

namespace WhaleDeck.Contracts.Applications;

/// <summary>Public, versioned bundle identity shared by the catalog and host installer.</summary>
public sealed record BundledApplicationDefinition(string Id, string Name, string Description, string TemplateId,
    string Version, string Image, string? SourceSnapshotSha256, string OperatingSystem, string Architecture,
    string DefaultPorts, string? DataTarget, SiteExampleDefaults? SiteExample = null);

public sealed record SiteExampleDefaults(int Port, decimal Cpu, int MemoryMiB, int Pids);

public static class BundledApplications
{
    public const string PurchaseTemplateId = "bundled-purchase-list-generator";
    public static BundledApplicationDefinition Purchase { get; } = Read<BundledApplicationDefinition>("purchase-list-generator");
    public static IReadOnlyList<BundledApplicationDefinition> All { get; } =
        Array.AsReadOnly<BundledApplicationDefinition>([Purchase, .. ReadSiteExamples()]);

    public static BundledApplicationDefinition? ForTemplate(string? templateId) =>
        templateId?.StartsWith("bundled-", StringComparison.Ordinal) == true
            ? All.SingleOrDefault(item => item.TemplateId == templateId)
                ?? throw new InvalidOperationException("Unknown bundled application template.")
            : null;

    private sealed record ExampleImage(string Title, string Version, string Manifest, int HostPort,
        Dictionary<string, string> Dependencies);
    private sealed record ExampleCatalog(string Platform, int Port, decimal Cpu, int MemoryMiB, int Pids,
        Dictionary<string, ExampleImage> Images);

    private static IEnumerable<BundledApplicationDefinition> ReadSiteExamples()
    {
        var catalog = Read<ExampleCatalog>("site-examples");
        if (catalog.Platform != "linux/amd64" || catalog.Port != 8080 || catalog.Images.Count != 3)
            throw new InvalidOperationException("Unexpected site example catalog.");
        var defaults = new SiteExampleDefaults(catalog.Port, catalog.Cpu, catalog.MemoryMiB, catalog.Pids);
        foreach (var name in new[] { "dotnet", "node", "python" })
        {
            var image = catalog.Images[name];
            var id = "packing-" + name;
            var dependency = name == "node" ? $"，使用 Vue {image.Dependencies["vue"]}" : "";
            yield return new(id, "装箱计算器 · " + image.Title, $"网站示例{dependency}。输入零件数量，计算需要多少纸箱。",
                "bundled-" + id, image.Version, image.Manifest, null, "linux", "amd64",
                $"127.0.0.1:{image.HostPort}:{catalog.Port}/tcp", null, defaults);
        }
    }

    private static T Read<T>(string name)
    {
        using var stream = typeof(BundledApplications).Assembly.GetManifestResourceStream(
            $"WhaleDeck.Contracts.Applications.{name}.json")
            ?? throw new InvalidOperationException("Bundled application identity is missing.");
        return JsonSerializer.Deserialize<T>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Bundled application identity is invalid.");
    }
}
