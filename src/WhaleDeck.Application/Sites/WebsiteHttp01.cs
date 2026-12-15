using System.Net;

namespace WhaleDeck.Application.Sites;

public static class WebsiteHttp01
{
    public static bool Eligible(SiteListener listener) =>
        listener.Port == 80 && IPAddress.TryParse(listener.Address, out var address) && !IPAddress.IsLoopback(address);

    public static void RequireSelection(StaticSiteDefinition site, IReadOnlyList<SiteListener>? tls)
    {
        if (!site.AllowHttp01) return;
        if (!site.Listeners.Any(listener => Eligible(listener) && tls?.Contains(listener) != true))
            throw new ArgumentException("WEBSITE_ACME_HTTP_REQUIRED");
        _ = WebsiteAcmeNames.Normalize(site.Hostnames);
    }

    public static void RequirePublished(WebsitePublicationStatus status, WebsiteRuntimeView runtime, WebsiteAcmeRequest request)
    {
        var spec = request.Normalize();
        var published = status.PublishedDraft;
        if (status.HostBusy || status.ActivePublication is not null || status.Draft.SiteId != spec.SiteId ||
            published is null || published.SiteId != spec.SiteId || published.Routing.Id != spec.SiteId ||
            status.PublishedVersion != spec.PublishedVersion || published.State != "Draft")
            throw new InvalidOperationException("WEBSITE_ACME_PUBLICATION_CHANGED");
        if (!published.Routing.AllowHttp01 || !runtime.Enabled || !runtime.SupportsTls ||
            !published.Routing.Listeners.Any(listener => Eligible(listener) && runtime.Allocation.Contains(listener) &&
                published.Tls?.Listeners.Contains(listener) != true))
            throw new InvalidOperationException("WEBSITE_ACME_HTTP_REQUIRED");
        if (!spec.Domains.All(name => published.Routing.Hostnames.Contains(name, StringComparer.Ordinal)))
            throw new InvalidOperationException("WEBSITE_ACME_HOST_NOT_PUBLISHED");
    }

    public static void RequireRoute(StaticSiteRuntimePlan plan, Guid siteId, WebsiteAcmeChallenge challenge)
    {
        var site = plan.HostConfiguration.Sites.SingleOrDefault(item => item.Id == siteId);
        if (site is null || !site.AllowHttp01 || !site.Hostnames.Contains(challenge.Hostname, StringComparer.Ordinal) ||
            !site.Listeners.Any(listener => Eligible(listener) &&
                plan.TlsReferences?.Any(reference => reference.SiteId == siteId &&
                    reference.Selection.Listeners.Contains(listener)) != true))
            throw new InvalidOperationException("WEBSITE_ACME_HTTP_REQUIRED");
        var name = WebsiteAcmeNames.Normalize([challenge.Hostname])[0];
        var token = challenge.Token;
        if (name != challenge.Hostname || token is not { Length: >= 22 and <= 512 } || !Base64Url(token) ||
            challenge.KeyAuthorization is null || challenge.KeyAuthorization.Length != token.Length + 44 ||
            !challenge.KeyAuthorization.StartsWith(token + ".", StringComparison.Ordinal) ||
            !Base64Url(challenge.KeyAuthorization[(token.Length + 1)..]))
            throw new ArgumentException("WEBSITE_ACME_CHALLENGE_INVALID");
    }

    private static bool Base64Url(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
