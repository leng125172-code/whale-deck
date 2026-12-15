using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

internal static class SiteTlsHealthProbe
{
    internal static bool ValidProbe(SiteRuntimeProbe probe)
    {
        if (probe is null || probe.Port is < 20000 or > 20127 || probe.Host is not { Length: > 0 and <= 255 } ||
            probe.Host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-' and not ':' and not '[' and not ']')) return false;
        if (probe.Tls is not { } tls) return true;
        try { _ = WebsiteDraftTls.RevisionDirectory(tls.CertificateId, tls.CertificateVersion, tls.PublicSha256); return true; }
        catch (ArgumentException) { return false; }
    }

    internal static string PeerName(string host) => host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;

    internal static async Task<int> VerifyAsync(Stream transport, X509Certificate2 expected, string host, string generation,
        TimeProvider clock, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!ValidProbe(new(20000, host)) || !WebsitePublicationData.Hex(generation)) throw new ArgumentException("SITE_RUNTIME_TLS_PROBE_INVALID");
        token.ThrowIfCancellationRequested();
        var name = PeerName(host); var pin = expected.GetCertHash(HashAlgorithmName.SHA256);
        using var tls = new SslStream(transport, leaveInnerStreamOpen: true, (_, certificate, _, errors) =>
        {
            var now = clock.GetUtcNow();
            return certificate is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                now >= new DateTimeOffset(expected.NotBefore.ToUniversalTime()) && now < new DateTimeOffset(expected.NotAfter.ToUniversalTime()) &&
                expected.MatchesHostname(name, allowWildcards: true, allowCommonName: false) &&
                CryptographicOperations.FixedTimeEquals(pin, certificate.GetCertHash(HashAlgorithmName.SHA256));
        });
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true },
                AllowRenegotiation = false }, token);
            var headerHost = name.Contains(':', StringComparison.Ordinal) ? "[" + name + "]" : name;
            await tls.WriteAsync(Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + headerHost + "\r\nConnection: close\r\n\r\n"), token);
            await tls.FlushAsync(token);
            var bytes = new byte[16384]; var used = 0;
            while (used < bytes.Length)
            {
                var count = await tls.ReadAsync(bytes.AsMemory(used), token);
                if (count == 0) break;
                used += count;
                if (bytes.AsSpan(0, used).IndexOf("\r\n\r\n"u8) is var end && end >= 0)
                {
                    var lines = Encoding.ASCII.GetString(bytes, 0, end).Split("\r\n", StringSplitOptions.None);
                    var markers = lines.Skip(1).Where(line => line.StartsWith("X-WhaleDeck-Site-Generation:", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (lines[0].Length >= 12 && (lines[0].Length == 12 || lines[0][12] == ' ') && (lines[0].StartsWith("HTTP/1.0 ", StringComparison.Ordinal) || lines[0].StartsWith("HTTP/1.1 ", StringComparison.Ordinal)) &&
                        char.IsAsciiDigit(lines[0][9]) && char.IsAsciiDigit(lines[0][10]) && char.IsAsciiDigit(lines[0][11]) &&
                        clock.GetUtcNow() >= new DateTimeOffset(expected.NotBefore.ToUniversalTime()) && clock.GetUtcNow() < new DateTimeOffset(expected.NotAfter.ToUniversalTime()) && markers.Length == 1 &&
                        markers[0]["X-WhaleDeck-Site-Generation:".Length..].Trim() == generation)
                        return int.Parse(lines[0].AsSpan(9, 3), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                }
            }
            throw new InvalidOperationException("SITE_RUNTIME_TLS_GENERATION_UNCONFIRMED");
        }
        catch (Exception error) when (error is IOException or AuthenticationException or CryptographicException)
        { throw new InvalidOperationException("SITE_RUNTIME_TLS_PEER_UNCONFIRMED"); }
    }
}
