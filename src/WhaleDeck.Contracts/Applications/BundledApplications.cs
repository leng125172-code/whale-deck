using System.Text.Json;

namespace WhaleDeck.Contracts.Applications;

/// <summary>Public, versioned bundle identity shared by the catalog and host installer.</summary>
public sealed record BundledApplicationDefinition(string Id, string Name, string Description, string TemplateId,
    string Version, string Image, string SourceSnapshotSha256, string OperatingSystem, string Architecture,
    string DefaultPorts, string DataTarget);

public static class BundledApplications
{
    public const string PurchaseTemplateId = "bundled-purchase-list-generator";
    public static BundledApplicationDefinition Purchase { get; } = ReadPurchase();

    public static BundledApplicationDefinition? ForTemplate(string? templateId) =>
        templateId == PurchaseTemplateId ? Purchase :
        templateId?.StartsWith("bundled-", StringComparison.Ordinal) == true
            ? throw new InvalidOperationException("Unknown bundled application template.") : null;

    private static BundledApplicationDefinition ReadPurchase()
    {
        using var stream = typeof(BundledApplications).Assembly.GetManifestResourceStream(
            "WhaleDeck.Contracts.Applications.purchase-list-generator.json")
            ?? throw new InvalidOperationException("Bundled application identity is missing.");
        return JsonSerializer.Deserialize<BundledApplicationDefinition>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Bundled application identity is invalid.");
    }
}
