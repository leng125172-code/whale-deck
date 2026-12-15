using System.Globalization;
using System.Text;

namespace WhaleDeck.Application.Sites;

/// <summary>
/// Renders an nginx http-context include, with generated paths and no directives from input.
/// The hosting process must supply its own global logging, MIME types and runtime configuration.
/// </summary>
public static class StaticSiteNginxConfiguration
{
    public static string Render(StaticSiteConfiguration configuration, string? generation = null)
        => RenderCore(configuration, generation, null, false);

    public static string RenderTls(StaticSiteTlsConfiguration configuration, string? generation = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return RenderCore(configuration.Runtime.ContainerConfiguration, generation,
            (id, socket) => configuration.CertificateFor(id, socket)?.Directory, configuration.Bindings.Count > 0, configuration.Runtime);
    }

    public static string RenderTlsPlan(StaticSiteRuntimePlan plan, string? generation = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return RenderCore(plan.ContainerConfiguration, generation, plan.CertificateDirectoryFor, plan.TlsReferences is not null, plan);
    }

    private static string RenderCore(StaticSiteConfiguration configuration, string? generation,
        Func<Guid, SiteListener, string?>? certificateDirectory, bool hasTls, StaticSiteRuntimePlan? runtime = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (generation is not null && (generation.Length != 64 || generation.Any(c => !char.IsAsciiHexDigitLower(c))))
            throw new ArgumentException("The site generation is invalid.", nameof(generation));
        if (hasTls && runtime is not null)
        {
            foreach (var host in runtime.HostConfiguration.Sites.Where(site => site.HttpsRedirect is { StatusCode: not 0 }))
            {
                var tls = runtime.Bindings.Where(binding => host.Listeners.Contains(binding.Host) &&
                    certificateDirectory!(host.Id, new SiteListener("0.0.0.0", binding.ContainerPort)) is not null)
                    .Select(binding => binding.Host).ToArray();
                WebsiteHttpsRedirect.RequireSelection(host, tls);
            }
        }
        var text = new StringBuilder("""
              map "" $site_id { default unmatched; }
              log_format site_json escape=json '{"site":"$site_id","status":$status,"bytes":$body_bytes_sent,"seconds":$request_time}';
              access_log /dev/stdout site_json;
              client_max_body_size 1m;
              send_timeout 30s;
              keepalive_timeout 15s;
            """);
        text.Append('\n');
        // One counter per site, shared by every hostname and listener, including HTTPS.
        if (configuration.Sites.Any(site => site.TransferLimits?.MaxConcurrentRequests > 0))
            text.AppendLine("  limit_conn_zone $site_id zone=website_requests:128k;");
        if (hasTls)
        {
            // Protocol negotiation starts with the default server, before SNI selects a site.
            text.AppendLine("  ssl_protocols TLSv1.2 TLSv1.3;");
            text.AppendLine("  ssl_session_tickets off;");
            text.AppendLine("  ssl_session_cache off;");
        }
        var sockets = configuration.Sites.SelectMany(site => site.Listeners).Distinct()
            .OrderBy(socket => socket.Address, StringComparer.Ordinal).ThenBy(socket => socket.Port);
        foreach (var socket in sockets)
        {
            var sites = configuration.Sites.Where(site => site.Listeners.Contains(socket))
                .OrderByDescending(site => site.IsDefault).ToArray();
            var firstListen = true;
            var encrypted = certificateDirectory?.Invoke(sites[0].Id, socket) is not null;
            // Never let the first named site become nginx's implicit catch-all.
            if (!sites.Any(site => site.IsDefault))
            {
                text.AppendLine("  server {");
                AppendListen(text, socket, true, firstListen, encrypted);
                firstListen = false;
                text.AppendLine("    server_name _;");
                text.AppendLine("    set $site_id unmatched;");
                AppendGeneration(text, generation);
                if (encrypted) text.AppendLine("    ssl_reject_handshake on;");
                text.AppendLine("    return 404;");
                text.AppendLine("  }");
            }
            foreach (var site in sites)
            {
                text.AppendLine("  server {");
                AppendListen(text, socket, site.IsDefault, firstListen, encrypted);
                firstListen = false;
                text.Append("    server_name ").Append(site.Hostnames.Count == 0 ? "_" : string.Join(' ', site.Hostnames)).AppendLine(";");
                if (certificateDirectory?.Invoke(site.Id, socket) is { } directory)
                {
                    text.Append("    ssl_certificate ").Append(directory).AppendLine("/fullchain.pem;");
                    text.Append("    ssl_certificate_key ").Append(directory).AppendLine("/privkey.pem;");
                }
                text.Append("    set $site_id ").Append(site.Id.ToString("N")).AppendLine(";");
                text.Append("    root /srv/whaledeck/sites/").Append(site.Id.ToString("N")).AppendLine("/public;");
                text.AppendLine("    index index.html;");
                text.AppendLine("    autoindex off;");
                text.AppendLine("    disable_symlinks on;");
                text.AppendLine("    absolute_redirect off;");
                text.AppendLine("    add_header X-Content-Type-Options nosniff always;");
                AppendGeneration(text, generation);
                text.AppendLine("    if ($request_method !~ ^(GET|HEAD)$) { return 405; }");
                if (site.AllowHttp01 && !encrypted && runtime is not null && site.Hostnames.Count > 0 &&
                    runtime.Bindings.Any(binding => binding.ContainerPort == socket.Port && StaticSiteConfiguration.SupportsHttp01(binding.Host)))
                    AppendHttp01(text, generation);
                text.AppendLine("    location ~ (^|/)\\. { return 404; }");
                if (!encrypted && site.HttpsRedirect is { StatusCode: not 0 } redirect)
                {
                    // A preliminary plan without certificates must never serve the site's HTTP files.
                    if (!hasTls) text.AppendLine("    location / { return 404; }");
                    else
                    {
                        var port = redirect.Port == 443 ? "" : ":" + redirect.Port.ToString(CultureInfo.InvariantCulture);
                        text.Append("    location / { return ").Append(redirect.StatusCode.ToString(CultureInfo.InvariantCulture))
                            .Append(" https://").Append(redirect.Hostname).Append(port).AppendLine("$request_uri; }");
                    }
                }
                else if (site.TransferLimits is { MaxConcurrentRequests: > 0 } or { DownloadKiBPerSecond: > 0 })
                {
                    var limits = site.TransferLimits;
                    text.AppendLine("    location / {");
                    if (limits.MaxConcurrentRequests > 0)
                    {
                        text.Append("      limit_conn website_requests ").Append(limits.MaxConcurrentRequests.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
                        text.AppendLine("      limit_conn_status 429;");
                    }
                    if (limits.DownloadKiBPerSecond > 0)
                        text.Append("      limit_rate ").Append(limits.DownloadKiBPerSecond.ToString(CultureInfo.InvariantCulture)).AppendLine("k;");
                    text.AppendLine("      try_files $uri $uri/ =404;");
                    text.AppendLine("    }");
                }
                else text.AppendLine("    location / { try_files $uri $uri/ =404; }");
                text.AppendLine("  }");
            }
        }
        return text.ToString();
    }

    private static void AppendHttp01(StringBuilder text, string? generation)
    {
        // Only a short-lived, separate HTTP responder can serve this prefix. Never use the site's files.
        text.AppendLine("    location ^~ /.well-known/acme-challenge/ {");
        text.AppendLine("      access_log off;");
        text.AppendLine("      error_log /dev/null crit;");
        text.AppendLine("      if ($http_host = '') { return 404; }");
        text.AppendLine("      if ($request_uri !~ \"^/[.]well-known/acme-challenge/[A-Za-z0-9_-]{22,512}$\") { return 404; }");
        text.AppendLine("      proxy_pass_request_headers off;");
        text.AppendLine("      proxy_pass_request_body off;");
        text.AppendLine("      proxy_set_header Content-Length '';");
        text.AppendLine("      proxy_set_header Host $host;");
        text.AppendLine("      proxy_set_header X-Website-Id $site_id;");
        text.Append("      proxy_set_header X-Website-Generation ").Append(generation ?? "pending").AppendLine(";");
        text.AppendLine("      proxy_connect_timeout 1s;");
        text.AppendLine("      proxy_read_timeout 3s;");
        text.AppendLine("      proxy_next_upstream off;");
        text.AppendLine("      error_page 502 503 504 =404 @acme_absent;");
        text.AppendLine("      proxy_pass http://unix:/runtime/http01.sock:;");
        text.AppendLine("    }");
        text.AppendLine("    location @acme_absent { return 404; }");
    }

    private static void AppendGeneration(StringBuilder text, string? generation)
    {
        if (generation is not null)
            text.Append("    add_header X-WhaleDeck-Site-Generation ").Append(generation).AppendLine(" always;");
    }

    private static void AppendListen(StringBuilder text, SiteListener socket, bool isDefault, bool firstListen, bool encrypted)
    {
        text.Append("    listen ");
        if (socket.Address.Contains(':', StringComparison.Ordinal)) text.Append('[').Append(socket.Address).Append(']');
        else text.Append(socket.Address);
        text.Append(':').Append(socket.Port.ToString(CultureInfo.InvariantCulture));
        if (encrypted) text.Append(" ssl");
        if (isDefault) text.Append(" default_server");
        if (firstListen && socket.Address.Contains(':', StringComparison.Ordinal)) text.Append(" ipv6only=on");
        text.AppendLine(";");
    }
}
