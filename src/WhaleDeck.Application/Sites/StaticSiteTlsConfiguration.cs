using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Sites;

/// <summary>Server-side input only. The material remains owned by the caller.</summary>
public sealed record SiteTlsSelection(Guid SiteId, IReadOnlyList<SiteListener> Listeners,
    Guid CertificateId, long CertificateVersion, WebsiteCertificateMaterial Material)
{
    public override string ToString() => "Website TLS selection [private material redacted]";
}

/// <summary>An immutable public certificate revision, without a private key or caller-supplied path.</summary>
public sealed class StaticSiteTlsCertificate
{
    public Guid Id { get; }
    public long Version { get; }
    public string PublicSha256 { get; }
    public string LeafSha256 { get; }
    public string ChainPem { get; }
    public string Directory => "/runtime/tls/" + Id.ToString("N") + "/" +
        Version.ToString(CultureInfo.InvariantCulture) + "-" + PublicSha256;

    internal StaticSiteTlsCertificate(Guid id, long version, WebsiteCertificateMaterial material)
    {
        Id = id; Version = version;
        ChainPem = material.ExportCertificateChainPem();
        LeafSha256 = material.Information.Sha256;
        // Match the public revision digest used by certificate storage.
        PublicSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            ChainPem + "\n" + JsonSerializer.Serialize(material.Information))));
    }
}

public sealed record StaticSiteTlsBinding(Guid SiteId, IReadOnlyList<SiteListener> Listeners,
    StaticSiteTlsCertificate Certificate);

/// <summary>
/// Validates TLS selections against an allocated static-site plan. This is configuration data,
/// not authorization, certificate trust validation, private-key delivery or publication.
/// </summary>
public sealed class StaticSiteTlsConfiguration
{
    public StaticSiteRuntimePlan Runtime { get; }
    public IReadOnlyList<StaticSiteTlsBinding> Bindings { get; }
    public string Generation { get; }
    public string Include { get; }

    private StaticSiteTlsConfiguration(StaticSiteRuntimePlan runtime, StaticSiteTlsBinding[] bindings)
    {
        Runtime = runtime;
        Bindings = Array.AsReadOnly(bindings);
        Generation = bindings.Length == 0 ? runtime.Generation : Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(runtime.TopologySha256 + "\n" + StaticSiteNginxConfiguration.RenderTls(this))));
        Include = StaticSiteNginxConfiguration.RenderTls(this, Generation);
        if (Encoding.UTF8.GetByteCount(Include) > 4 * 1024 * 1024) throw Invalid();
    }

    public static StaticSiteTlsConfiguration Create(StaticSiteRuntimePlan runtime,
        IReadOnlyList<SiteTlsSelection> selections, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(selections);
        if (selections.Count > 512) throw Invalid();
        var bindings = new List<StaticSiteTlsBinding>();
        var ids = new HashSet<Guid>();
        var revisions = new Dictionary<(Guid, long), StaticSiteTlsCertificate>();
        long publicBytes = 0;
        foreach (var selection in selections)
        {
            if (selection is null || !ids.Add(selection.SiteId) || selection.CertificateId == Guid.Empty ||
                selection.CertificateVersion < 1 || selection.Material is null || selection.Listeners is null ||
                selection.Listeners.Count is < 1 or > 16) throw Invalid();
            var site = runtime.HostConfiguration.Sites.SingleOrDefault(site => site.Id == selection.SiteId);
            if (site is null || site.Hostnames.Count == 0) throw Invalid();
            var listeners = selection.Listeners.Select(StaticSiteConfiguration.NormalizeListener)
                .OrderBy(listener => listener.Address, StringComparer.Ordinal).ThenBy(listener => listener.Port).ToArray();
            if (listeners.Distinct().Count() != listeners.Length || listeners.Any(listener => !site.Listeners.Contains(listener)))
                throw Invalid();
            foreach (var name in site.Hostnames)
                selection.Material.CheckHostnameAndTime(name.StartsWith('[') ? name[1..^1] : name, now);
            var certificate = new StaticSiteTlsCertificate(selection.CertificateId, selection.CertificateVersion, selection.Material);
            var key = (certificate.Id, certificate.Version);
            if (revisions.TryGetValue(key, out var existing))
            {
                if (existing.PublicSha256 != certificate.PublicSha256) throw Invalid();
                certificate = existing;
            }
            else
            {
                publicBytes += Encoding.UTF8.GetByteCount(certificate.ChainPem);
                if (publicBytes > 16 * 1024 * 1024) throw Invalid();
                revisions.Add(key, certificate);
            }
            bindings.Add(new(site.Id, Array.AsReadOnly(listeners), certificate));
        }
        // TLS is a socket property in nginx. A named HTTP site cannot share a TLS socket.
        foreach (var socket in runtime.HostConfiguration.Sites.SelectMany(site => site.Listeners).Distinct())
        {
            var protocols = runtime.HostConfiguration.Sites.Where(site => site.Listeners.Contains(socket))
                .Select(site => bindings.Any(binding => binding.SiteId == site.Id && binding.Listeners.Contains(socket))).Distinct();
            if (protocols.Skip(1).Any()) throw Invalid();
        }
        return new(runtime, bindings.OrderBy(binding => binding.SiteId).ToArray());
    }

    internal StaticSiteTlsCertificate? CertificateFor(Guid siteId, SiteListener containerSocket)
    {
        var host = Runtime.Bindings.Single(binding => binding.ContainerPort == containerSocket.Port).Host;
        return Bindings.SingleOrDefault(binding => binding.SiteId == siteId && binding.Listeners.Contains(host))?.Certificate;
    }

    private static ArgumentException Invalid() => new("SITE_TLS_BINDING_INVALID");
}
