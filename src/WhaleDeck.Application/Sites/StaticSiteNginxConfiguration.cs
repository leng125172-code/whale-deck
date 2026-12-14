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
            (id, socket) => configuration.CertificateFor(id, socket)?.Directory, configuration.Bindings.Count > 0);
    }

    public static string RenderTlsPlan(StaticSiteRuntimePlan plan, string? generation = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return RenderCore(plan.ContainerConfiguration, generation, plan.CertificateDirectoryFor, plan.TlsReferences is not null);
    }

    private static string RenderCore(StaticSiteConfiguration configuration, string? generation,
        Func<Guid, SiteListener, string?>? certificateDirectory, bool hasTls)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (generation is not null && (generation.Length != 64 || generation.Any(c => !char.IsAsciiHexDigitLower(c))))
            throw new ArgumentException("The site generation is invalid.", nameof(generation));
        var text = new StringBuilder("""
              map "" $site_id { default unmatched; }
              log_format site_json escape=json '{"site":"$site_id","status":$status,"bytes":$body_bytes_sent,"seconds":$request_time}';
              access_log /dev/stdout site_json;
              client_max_body_size 1m;
              send_timeout 30s;
              keepalive_timeout 15s;
            """);
        text.Append('\n');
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
                text.AppendLine("    location ~ (^|/)\\. { return 404; }");
                text.AppendLine("    location / { try_files $uri $uri/ =404; }");
                text.AppendLine("  }");
            }
        }
        return text.ToString();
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
