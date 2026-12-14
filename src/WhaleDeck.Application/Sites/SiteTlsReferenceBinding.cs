namespace WhaleDeck.Application.Sites;

/// <summary>Public fixed-revision routing data; does not establish key possession or deployment authority.</summary>
public sealed record SiteTlsReferenceBinding(Guid SiteId, WebsiteDraftTlsSnapshot Selection);

internal static class SiteTlsReferences
{
    internal static IReadOnlyList<SiteTlsReferenceBinding>? Normalize(StaticSiteRuntimePlan runtime,
        IReadOnlyList<SiteTlsReferenceBinding> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (references.Count > 512) throw Invalid();
        if (references.Count == 0) return null;
        var result = new List<SiteTlsReferenceBinding>();
        var ids = new HashSet<Guid>();
        var revisions = new Dictionary<(Guid, long), string>();
        foreach (var reference in references)
        {
            if (reference is null || reference.Selection is null || !ids.Add(reference.SiteId)) throw Invalid();
            var site = runtime.HostConfiguration.Sites.SingleOrDefault(site => site.Id == reference.SiteId) ?? throw Invalid();
            var selected = WebsiteDraftTls.Normalize(reference.Selection, site);
            var key = (selected.CertificateId, selected.CertificateVersion);
            if (revisions.TryGetValue(key, out var digest) && digest != selected.PublicSha256) throw Invalid();
            revisions[key] = selected.PublicSha256;
            result.Add(new(site.Id, selected));
        }
        foreach (var socket in runtime.HostConfiguration.Sites.SelectMany(site => site.Listeners).Distinct())
        {
            var protocols = runtime.HostConfiguration.Sites.Where(site => site.Listeners.Contains(socket))
                .Select(site => result.Any(binding => binding.SiteId == site.Id && binding.Selection.Listeners.Contains(socket))).Distinct();
            if (protocols.Skip(1).Any()) throw Invalid();
        }
        return Array.AsReadOnly(result.OrderBy(binding => binding.SiteId).ToArray());
    }

    private static ArgumentException Invalid() => new("SITE_TLS_BINDING_INVALID");
}
