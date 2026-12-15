namespace WhaleDeck.Application.Sites;

/// <summary>Fixed public authority. No request header or URL is used to select a destination.</summary>
public sealed record WebsiteHttpsRedirect(string Hostname, int Port, int StatusCode)
{
    public void Validate()
    {
        if (StatusCode == 0 && Hostname == "" && Port == 0) return;
        if (StatusCode is not (307 or 308) || Port is < 1 or > 65535 ||
            string.IsNullOrEmpty(Hostname) || Hostname.Length > 254)
            throw Invalid();
        try
        {
            if (StaticSiteConfiguration.NormalizeHostname(Hostname) != Hostname) throw Invalid();
        }
        catch (ArgumentException) { throw Invalid(); }
    }

    public static void RequireSelection(StaticSiteDefinition routing, IReadOnlyList<SiteListener>? tls)
    {
        if (routing.HttpsRedirect is not { StatusCode: not 0 } target) return;
        target.Validate();
        if (!routing.Hostnames.Contains(target.Hostname, StringComparer.Ordinal) ||
            tls is null || !tls.Any(endpoint => endpoint.Port == target.Port && routing.Listeners.Contains(endpoint)) ||
            !routing.Listeners.Any(endpoint => !tls.Contains(endpoint)) ||
            routing.Listeners.Any(endpoint => endpoint.Port == target.Port && !tls.Contains(endpoint)))
            throw Invalid();
    }

    private static ArgumentException Invalid() => new("WEBSITE_HTTPS_REDIRECT_INVALID");
}
