using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

internal static class SiteHostHttpProbe
{
    [SupportedOSPlatform("linux")]
    internal static async Task VerifyAsync(SiteRuntimeBridge bridge, string generation,
        IReadOnlyList<SiteRuntimeProbe> probes, SitePublicationFiles files, CancellationToken token)
    {
        var local = NetworkInterface.GetAllNetworkInterfaces().SelectMany(item => item.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address).Distinct().ToArray();
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(2), MaxResponseHeadersLength = 16
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        foreach (var probe in probes)
        {
            var binding = bridge.Bindings.SingleOrDefault(binding => binding.ContainerPort == probe.Port)
                ?? throw new InvalidOperationException("SITE_RUNTIME_HTTP_BINDING_INVALID");
            var address = ProbeAddress(binding.Host, local);
            if (probe.Tls is not null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var expected = files.ReadTlsPeer(probe.Tls, probe.Host, TimeProvider.System);
                using var socket = new TcpClient(address.AddressFamily);
                try
                {
                    await socket.ConnectAsync(address, binding.Host.Port, timeout.Token);
                    await SiteTlsHealthProbe.VerifyAsync(socket.GetStream(), expected, probe.Host, generation, TimeProvider.System, timeout.Token);
                }
                catch (Exception error) when (error is SocketException or IOException or InvalidOperationException)
                { throw new InvalidOperationException("SITE_RUNTIME_HOST_TLS_UNCONFIRMED"); }
                continue;
            }
            using var request = new HttpRequestMessage(HttpMethod.Head, new UriBuilder(Uri.UriSchemeHttp, address.ToString(), binding.Host.Port).Uri);
            request.Headers.Host = probe.Host;
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.Headers.TryGetValues("X-WhaleDeck-Site-Generation", out var values) ||
                    !values.SequenceEqual(new[] { generation })) throw new InvalidOperationException("SITE_RUNTIME_HOST_HTTP_UNCONFIRMED");
            }
            catch (HttpRequestException) { throw new InvalidOperationException("SITE_RUNTIME_HOST_HTTP_UNAVAILABLE"); }
        }
    }

    internal static IPAddress ProbeAddress(SiteListener binding, IReadOnlyCollection<IPAddress> localAddresses)
    {
        var address = IPAddress.Parse(binding.Address);
        if (address.Equals(IPAddress.Any)) return IPAddress.Loopback;
        if (address.Equals(IPAddress.IPv6Any)) return IPAddress.IPv6Loopback;
        if (!IPAddress.IsLoopback(address) && !localAddresses.Contains(address))
            throw new InvalidOperationException("SITE_RUNTIME_HOST_ADDRESS_NOT_LOCAL");
        return address;
    }
}
