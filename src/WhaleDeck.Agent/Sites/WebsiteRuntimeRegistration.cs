using System.Runtime.Versioning;
using System.Text.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>Root-owned installation policy. Its authority never comes from an RPC request.</summary>
[SupportedOSPlatform("linux")]
public sealed class WebsiteRuntimeRegistration : IDisposable
{
    private static readonly HashSet<string> EnabledFields = ["schemaVersion", "enabled", "resourceId", "imageId", "runtimeUser", "operationId", "allocation", "protectedListeners"];
    private readonly string _profilePath;
    private readonly string _profileText;
    private readonly string _resourcesPath;
    private readonly string _resourcesText;
    internal ResourceRegistry Registry { get; }
    internal RegisteredSiteContent Content { get; }
    internal string ResourceId { get; }
    internal string ImageId { get; }
    internal string RuntimeUser { get; }
    internal Guid OperationId { get; }
    internal StaticSiteRuntimePlan Allocation { get; }
    internal IReadOnlyList<SiteListener> ProtectedListeners { get; }

    private WebsiteRuntimeRegistration(string profilePath, string profileText, string resourcesPath, string resourcesText,
        ResourceRegistry registry, RegisteredSiteContent content, string resourceId, string imageId, string runtimeUser,
        Guid operationId, StaticSiteRuntimePlan allocation, IReadOnlyList<SiteListener> protectedListeners)
    {
        _profilePath = profilePath; _profileText = profileText; _resourcesPath = resourcesPath; _resourcesText = resourcesText;
        Registry = registry; Content = content; ResourceId = resourceId; ImageId = imageId; RuntimeUser = runtimeUser;
        OperationId = operationId; Allocation = allocation; ProtectedListeners = protectedListeners;
    }

    public static WebsiteRuntimeRegistration? Load(IConfiguration configuration)
    {
        var path = configuration["Agent:WebsiteRuntimeRegistrationFile"] ?? "/etc/whaledeck/site-runtime.json";
        if (path.Length is < 1 or > 2048 || Path.GetFullPath(path) != path) throw Invalid();
        try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Invalid(); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        // The production entry point deliberately exposes no metadata-owner override.
        using var document = RegisteredSiteContent.ReadOwned(path, 0);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
        if (!enabled.GetBoolean())
        {
            if (root.EnumerateObject().Count() != 2) throw Invalid();
            return null;
        }
        if (root.EnumerateObject().Count() != EnabledFields.Count || root.EnumerateObject().Any(property => !EnabledFields.Contains(property.Name))) throw Invalid();
        var resourceId = root.GetProperty("resourceId").GetString();
        var image = root.GetProperty("imageId").GetString(); var user = root.GetProperty("runtimeUser").GetString();
        var operation = root.GetProperty("operationId").GetString();
        if (resourceId != "whaledeck.sites" || image is null || !image.StartsWith("sha256:", StringComparison.Ordinal) ||
            !WebsitePublicationData.Hex(image[7..]) || user is null ||
            !Guid.TryParseExact(operation, "N", out var operationId) || operationId == Guid.Empty || operationId.ToString("N") != operation) throw Invalid();
        var allocation = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), Listeners(root.GetProperty("allocation")));
        var reserved = Array.AsReadOnly(Listeners(root.GetProperty("protectedListeners")));
        SiteHostPortGuard.RequireNoOverlap(allocation, reserved);
        _ = new WebsitePublicationPolicy(WebsiteRuntimeBinding.Create(resourceId, RegisteredSiteContent.RootId,
            WebsitePublicationData.Bootstrap, allocation.TopologySha256, allocation.Bindings.Select(binding => binding.Host).ToArray()), reserved);
        var resourcesPath = configuration["Agent:ResourceRegistryFile"] ?? "/etc/whaledeck/resources.json";
        using var resources = RegisteredSiteContent.ReadOwned(resourcesPath, 0);
        if (resources.RootElement.ValueKind != JsonValueKind.Array || resources.RootElement.GetArrayLength() is < 1 or > 128) throw Invalid();
        var registry = new ResourceRegistry(resources.RootElement);
        var resource = registry.Require(resourceId, "site-publish");
        var stateRoot = configuration["Agent:WebsiteStateDirectory"] ?? "/var/lib/whaledeck-agent/sites";
        if (resource.Type != "SiteHost" || resource.ProtectionLevel != "ControlPlane" || resource.Path != stateRoot ||
            Path.GetFullPath(stateRoot) != stateRoot) throw Invalid();
        var content = RegisteredSiteContent.Open(configuration["Agent:FileRootRegistryFile"] ?? "/etc/whaledeck/file-roots.json",
            configuration["Agent:ManagedPathsFile"] ?? "/etc/whaledeck/managed-paths.json");
        try
        {
            var result = new WebsiteRuntimeRegistration(path, root.GetRawText(), resourcesPath, resources.RootElement.GetRawText(), registry,
                content, resourceId, image, user, operationId, allocation, reserved);
            result.ValidateCurrent(CancellationToken.None);
            return result;
        }
        catch { content.Dispose(); throw; }
    }

    internal Task RequireCurrent(CancellationToken token)
    {
        ValidateCurrent(token);
        return Task.CompletedTask;
    }

    private void ValidateCurrent(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var profile = RegisteredSiteContent.ReadOwned(_profilePath, 0);
        using var resources = RegisteredSiteContent.ReadOwned(_resourcesPath, 0);
        if (profile.RootElement.GetRawText() != _profileText || resources.RootElement.GetRawText() != _resourcesText)
            throw new InvalidOperationException("WEBSITE_RUNTIME_REGISTRATION_CHANGED");
        Content.RequireReadable(RuntimeUser);
    }

    private static SiteListener[] Listeners(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > 128) throw Invalid();
        return value.EnumerateArray().Select(item =>
        {
            if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 2 ||
                item.EnumerateObject().Any(property => property.Name is not ("address" or "port"))) throw Invalid();
            var port = item.GetProperty("port");
            if (port.ValueKind != JsonValueKind.Number || !port.TryGetInt32(out var number)) throw Invalid();
            return new SiteListener(item.GetProperty("address").GetString() ?? throw Invalid(), number);
        }).ToArray();
    }
    public void Dispose() => Content.Dispose();
    private static InvalidOperationException Invalid() => new("WEBSITE_RUNTIME_REGISTRATION_INVALID");
}
