using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Sites;

public sealed class WebsiteCertificateCrlSource : IWebsiteCertificateCrlSource, IDisposable
{
    private static readonly IPNetwork[] Denied = [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"), IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16"), IPNetwork.Parse("3fff::/20")
    ];
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> resolve;
    private readonly Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connect;
    private readonly SemaphoreSlim downloads = new(2);

    public WebsiteCertificateCrlSource() : this(Resolve, Connect) { }

    // Test assemblies can route approved public addresses to an owned HTTP fixture; no configuration enables this hook.
    internal WebsiteCertificateCrlSource(Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connect)
    {
        this.resolve = resolve; this.connect = connect;
    }

    public async Task<byte[]> FetchAsync(Uri address, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); RequireUrl(address);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var acquired = false;
        try
        {
            await downloads.WaitAsync(deadline.Token); acquired = true;
            var connections = 0;
            using var handler = new SocketsHttpHandler
            {
                ActivityHeadersPropagator = null, MaxResponseDrainSize = 0,
                AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 16,
                MaxConnectionsPerServer = 1, ConnectTimeout = TimeSpan.FromSeconds(3),
                PooledConnectionLifetime = TimeSpan.Zero,
                SslOptions = new SslClientAuthenticationOptions
                {
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    CertificateChainPolicy = new X509ChainPolicy
                    {
                        TrustMode = X509ChainTrustMode.System, DisableCertificateDownloads = true,
                        RevocationMode = X509RevocationMode.NoCheck, VerificationFlags = X509VerificationFlags.NoFlag
                    }
                },
                ConnectCallback = async (context, cancellation) =>
                {
                    if (Interlocked.Increment(ref connections) > 2 || !string.Equals(context.DnsEndPoint.Host.Trim('[', ']'), address.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase) || context.DnsEndPoint.Port != address.Port)
                        throw Refused();
                    var resolved = await resolve(address.IdnHost, cancellation);
                    if (resolved.Length is 0 or > 16 || resolved.Any(value => !Public(value))) throw Refused();
                    foreach (var ip in resolved.Select(Normalize).Distinct().Take(2))
                    {
                        try { return await connect(ip, address.Port, cancellation); }
                        catch (SocketException) { }
                    }
                    throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_UNAVAILABLE");
                }
            };
            handler.SslOptions.CertificateChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, address) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0)
                throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_RESPONSE_REJECTED");
            if (response.Content.Headers.ContentLength is > WebsiteCertificateCrlCheck.MaximumBytes)
                throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_TOO_LARGE");
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream(); var buffer = new byte[8192];
            while (true)
            {
                var read = await input.ReadAsync(buffer, deadline.Token);
                if (read == 0) break;
                if (output.Length + read > WebsiteCertificateCrlCheck.MaximumBytes)
                    throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_TOO_LARGE");
                output.Write(buffer, 0, read);
            }
            deadline.Token.ThrowIfCancellationRequested();
            if (output.Length == 0) throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_RESPONSE_REJECTED");
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_TIMEOUT"); }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException or AuthenticationException)
        { throw new WebsiteCertificateCrlSourceException("CRL_SOURCE_UNAVAILABLE"); }
        finally { if (acquired) downloads.Release(); }
    }

    internal static void RequireUrl(Uri address)
    {
        if (!address.IsAbsoluteUri || address.OriginalString.Length > 2048 || address.AbsoluteUri.Length > 2048 || !address.IsWellFormedOriginalString() || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || !address.IsDefaultPort ||
            address.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            address.IdnHost.EndsWith('.') || !address.IdnHost.Contains('.') && address.HostNameType == UriHostNameType.Dns)
            throw Refused();
    }

    internal static bool Public(IPAddress value)
    {
        if (value.AddressFamily == AddressFamily.InterNetworkV6 && value.ScopeId != 0) return false;
        var ip = Normalize(value);
        return (ip.AddressFamily == AddressFamily.InterNetwork || ip.AddressFamily == AddressFamily.InterNetworkV6 && GlobalV6.Contains(ip)) &&
            !Denied.Any(range => range.Contains(ip));
    }
    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    private static Task<IPAddress[]> Resolve(string host, CancellationToken token) => IPAddress.TryParse(host, out var ip)
        ? Task.FromResult(new[] { ip }) : Dns.GetHostAddressesAsync(host, token);
    private static async ValueTask<Stream> Connect(IPAddress address, int port, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), token);
            if (socket.RemoteEndPoint is not IPEndPoint endpoint || !Normalize(endpoint.Address).Equals(address)) throw Refused();
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
    private static WebsiteCertificateCrlSourceException Refused() => new("CRL_SOURCE_ADDRESS_REFUSED");
    public void Dispose() => downloads.Dispose();
}
