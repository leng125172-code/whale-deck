using System.Globalization;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>Exact allocation returned by the owned runtime lifecycle, never a browser field.</summary>
public sealed class SiteRuntimeBridge
{
    public Guid OperationId { get; }
    public string NetworkId { get; }
    public string TopologySha256 { get; }
    public IReadOnlyList<SitePortBinding> Bindings { get; }

    private SiteRuntimeBridge(Guid operationId, string networkId, StaticSiteRuntimePlan plan)
    {
        OperationId = operationId;
        NetworkId = networkId;
        TopologySha256 = plan.TopologySha256;
        Bindings = Array.AsReadOnly(plan.Bindings.ToArray());
    }

    public static SiteRuntimeBridge Create(Guid operationId, string networkId, StaticSiteRuntimePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (operationId == Guid.Empty || plan.Bindings.Count == 0) throw new ArgumentException("The site bridge allocation is invalid.");
        if (networkId.Length != 64 || networkId.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new ArgumentException("The site network identity is invalid.", nameof(networkId));
        return new(operationId, networkId, plan);
    }

    internal bool MatchesPorts(JsonElement ports, bool ignoreUnpublished = false)
    {
        if (ports.ValueKind != JsonValueKind.Object || ports.EnumerateObject()
            .Count(port => !ignoreUnpublished || port.Value.ValueKind != JsonValueKind.Null) != Bindings.Count) return false;
        foreach (var binding in Bindings)
        {
            if (!ports.TryGetProperty(binding.ContainerPort.ToString(CultureInfo.InvariantCulture) + "/tcp", out var values) ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != 1) return false;
            var value = values[0];
            if (value.GetProperty("HostIp").GetString() != binding.Host.Address ||
                value.GetProperty("HostPort").GetString() != binding.Host.Port.ToString(CultureInfo.InvariantCulture)) return false;
        }
        return true;
    }

    internal static bool HasOnlyOwnedEndpoint(JsonElement containers, string containerId) =>
        containers.ValueKind == JsonValueKind.Object && containers.EnumerateObject().Count() == 1 &&
        containers.TryGetProperty(containerId, out _);

    internal static bool HasNoPublishedPorts(JsonElement ports) => ports.ValueKind == JsonValueKind.Null ||
        ports.ValueKind == JsonValueKind.Object && ports.EnumerateObject().All(port => port.Value.ValueKind == JsonValueKind.Null);
}
