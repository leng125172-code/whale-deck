using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace WhaleDeck.Application.Sites;

public sealed record SitePortBinding(SiteListener Host, int ContainerPort);

/// <summary>A complete host snapshot translated to distinct, unprivileged container sockets.</summary>
public sealed class StaticSiteRuntimePlan
{
    public IReadOnlyList<SitePortBinding> Bindings { get; }
    public StaticSiteConfiguration HostConfiguration { get; }
    public StaticSiteConfiguration ContainerConfiguration { get; }
    public string TopologySha256 { get; }
    public string Generation { get; }
    public string Include { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SiteTlsReferenceBinding>? TlsReferences { get; }

    private StaticSiteRuntimePlan(SitePortBinding[] bindings, StaticSiteConfiguration configuration, StaticSiteConfiguration hostConfiguration,
        IReadOnlyList<SiteTlsReferenceBinding>? references = null)
    {
        HostConfiguration = hostConfiguration;
        Bindings = Array.AsReadOnly(bindings);
        ContainerConfiguration = configuration;
        TlsReferences = references;
        TopologySha256 = Hash(string.Join('\n', bindings.Select(binding =>
            $"{binding.Host.Address}|{binding.Host.Port.ToString(CultureInfo.InvariantCulture)}|{binding.ContainerPort.ToString(CultureInfo.InvariantCulture)}")));
        Generation = Hash(TopologySha256 + "\n" + StaticSiteNginxConfiguration.RenderTlsPlan(this));
        Include = StaticSiteNginxConfiguration.RenderTlsPlan(this, Generation);
        if (Encoding.UTF8.GetByteCount(Include) > 4 * 1024 * 1024) throw new ArgumentException("SITE_TLS_BINDING_INVALID");
    }

    public StaticSiteRuntimePlan WithTlsReferences(IReadOnlyList<SiteTlsReferenceBinding> references) =>
        new(Bindings.ToArray(), ContainerConfiguration, HostConfiguration, SiteTlsReferences.Normalize(this, references));

    internal string? CertificateDirectoryFor(Guid siteId, SiteListener socket)
    {
        if (TlsReferences is null) return null;
        var host = Bindings.Single(binding => binding.ContainerPort == socket.Port).Host;
        var selected = TlsReferences.SingleOrDefault(binding => binding.SiteId == siteId && binding.Selection.Listeners.Contains(host))?.Selection;
        return selected is null ? null : WebsiteDraftTls.RevisionDirectory(selected.CertificateId, selected.CertificateVersion, selected.PublicSha256);
    }

    public static StaticSiteRuntimePlan Create(StaticSiteConfiguration hostConfiguration, StaticSiteRuntimePlan? allocatedRuntime = null)
    {
        ArgumentNullException.ThrowIfNull(hostConfiguration);
        var sockets = hostConfiguration.Sites.SelectMany(site => site.Listeners).Distinct()
            .OrderBy(socket => socket.Address, StringComparer.Ordinal).ThenBy(socket => socket.Port).ToArray();
        // Bound Docker mappings and readiness work independently of the renderer's text budget.
        if (sockets.Length > 128 || hostConfiguration.Sites.Sum(site => site.Listeners.Count) > 256)
            throw new ArgumentException("The site runtime listener budget was exceeded.");
        var bindings = allocatedRuntime?.Bindings.ToArray() ?? sockets.Select((socket, index) => new SitePortBinding(socket, 20000 + index)).ToArray();
        return CreateBound(hostConfiguration, bindings);
    }

    public static StaticSiteRuntimePlan CreateAllocated(StaticSiteConfiguration hostConfiguration, IReadOnlyList<SiteListener> allocatedListeners)
    {
        ArgumentNullException.ThrowIfNull(hostConfiguration);
        ArgumentNullException.ThrowIfNull(allocatedListeners);
        if (allocatedListeners.Count > 128) throw new ArgumentException("The site allocation budget was exceeded.");
        var sockets = allocatedListeners.Select(StaticSiteConfiguration.NormalizeListener)
            .OrderBy(socket => socket.Address, StringComparer.Ordinal).ThenBy(socket => socket.Port).ToArray();
        if (sockets.Distinct().Count() != sockets.Length || sockets.Any(socket =>
            sockets.Any(other => other != socket && StaticSiteConfiguration.Overlaps(socket, other))))
            throw new ArgumentException("The site allocation is conflicting.");
        return CreateBound(hostConfiguration, sockets.Select((socket, index) => new SitePortBinding(socket, 20000 + index)).ToArray());
    }

    private static StaticSiteRuntimePlan CreateBound(StaticSiteConfiguration hostConfiguration, SitePortBinding[] bindings)
    {
        var sockets = hostConfiguration.Sites.SelectMany(site => site.Listeners).Distinct().ToArray();
        if (sockets.Length > 128 || hostConfiguration.Sites.Sum(site => site.Listeners.Count) > 256)
            throw new ArgumentException("The site runtime listener budget was exceeded.");
        var ports = bindings.ToDictionary(binding => binding.Host, binding => binding.ContainerPort);
        if (sockets.Any(socket => !ports.ContainsKey(socket)))
            throw new ArgumentException("The site runtime topology must be replaced before adding this listener.");
        var configuration = StaticSiteConfiguration.Create(hostConfiguration.Sites.Select(site =>
            new StaticSiteDefinition(site.Id, site.Listeners.Select(socket =>
                new SiteListener("0.0.0.0", ports[socket])).ToArray(), site.Hostnames, site.IsDefault) { AllowHttp01 = site.AllowHttp01 }).ToArray(), []);
        return new(bindings, configuration, hostConfiguration);
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
