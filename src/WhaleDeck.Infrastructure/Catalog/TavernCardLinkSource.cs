using System.Net;
using System.Net.Sockets;
using System.Text;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Catalog;

public sealed class TavernCardLinkSource : ITavernCardLinkSource, IDisposable
{
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "raw.githubusercontent.com", "files.catbox.moe", "cdn.discordapp.com"
    };

    private readonly HttpClient _client;
    private readonly SemaphoreSlim _downloads = new(4);

    public TavernCardLinkSource(string? proxyUrl = null) : this(CreateHandler(ProxyEndpoint(proxyUrl))) { }

    private static SocketsHttpHandler CreateHandler(DnsEndPoint? proxy) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        MaxResponseHeadersLength = 16,
        MaxResponseDrainSize = 0,
        ConnectTimeout = TimeSpan.FromSeconds(6),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = (context, token) => ConnectAsync(context, proxy, token)
    };

    internal TavernCardLinkSource(HttpMessageHandler handler) =>
        _client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<byte[]> DownloadAsync(string? url, CancellationToken token)
    {
        if (url is null || url.Length > 2048 || url.Any(value => char.IsControl(value) || char.IsWhiteSpace(value) || value == '\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new ArgumentException("TAVERN_CARD_LINK_INVALID");
        RequireApproved(uri);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var acquired = false;
        try
        {
            await _downloads.WaitAsync(deadline.Token);
            acquired = true;
            return await DownloadCoreAsync(uri, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("TAVERN_CARD_LINK_UNAVAILABLE"); }
        catch (HttpRequestException)
        { throw new InvalidOperationException("TAVERN_CARD_LINK_UNAVAILABLE"); }
        catch (IOException)
        { throw new InvalidOperationException("TAVERN_CARD_LINK_UNAVAILABLE"); }
        finally
        {
            if (acquired) _downloads.Release();
        }
    }

    private async Task<byte[]> DownloadCoreAsync(Uri uri, CancellationToken token)
    {
        for (var redirects = 0; redirects <= 3; redirects++)
        {
            RequireApproved(uri);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var reply = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (reply.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects == 3 || reply.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var next))
                    throw new ArgumentException("TAVERN_CARD_LINK_INVALID");
                uri = next;
                continue;
            }
            if (reply.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException("TAVERN_CARD_LINK_UNAVAILABLE");
            return await ReadAsync(reply.Content, token);
        }
        throw new ArgumentException("TAVERN_CARD_LINK_INVALID");
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, CancellationToken token)
    {
        var type = content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var limit = type switch
        {
            "application/json" => TavernCharacterCard.MaximumBytes,
            "image/png" or "image/apng" => TavernPngCard.MaximumBytes,
            null or "application/octet-stream" or "text/plain" or "application/zip" or "application/x-zip-compressed" => TavernCharxCard.MaximumBytes,
            _ => throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID")
        };
        if (content.Headers.ContentEncoding.Count != 0 || content.Headers.ContentLength > limit)
            throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID");

        await using var stream = await content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var block = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(block, token)) != 0)
        {
            if (buffer.Length + read > limit) throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID");
            buffer.Write(block, 0, read);
            if (buffer.Length > TavernCharacterCard.MaximumBytes)
            {
                var signature = buffer.GetBuffer().AsSpan(0, 8);
                if (!TavernCharxCard.HasSignature(signature) &&
                    (!TavernPngCard.HasSignature(signature) || buffer.Length > TavernPngCard.MaximumBytes))
                    throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID");
            }
        }
        return buffer.ToArray();
    }

    private static void RequireApproved(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.AbsoluteUri.Length > 2048 || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.HostNameType != UriHostNameType.Dns ||
            !AllowedHosts.Contains(uri.IdnHost))
            throw new ArgumentException("TAVERN_CARD_LINK_SOURCE_NOT_APPROVED");
    }

    private static DnsEndPoint? ProxyEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
            uri.Host.Length == 0 || uri.PathAndQuery != "/" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Port < 1)
            throw new InvalidOperationException("TAVERN_CARD_PROXY_CONFIGURATION_INVALID");
        return new(uri.IdnHost, uri.Port);
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, DnsEndPoint? proxy, CancellationToken token)
    {
        var target = context.DnsEndPoint;
        if (target.Port != 443 || !AllowedHosts.Contains(target.Host)) throw new IOException();
        var addresses = await Dns.GetHostAddressesAsync(target.Host, token);
        foreach (var address in addresses.Where(IsPublicAddress).OrderBy(address => address.AddressFamily).Take(8))
        {
            var endpoint = new IPEndPoint(address, target.Port);
            var socket = proxy is null ? new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                : new Socket(SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            attempt.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await socket.ConnectAsync((EndPoint?)proxy ?? endpoint, attempt.Token);
                var connected = new NetworkStream(socket, ownsSocket: true);
                if (proxy is null || await OpenTunnelAsync(connected, endpoint, attempt.Token)) return connected;
                await connected.DisposeAsync();
            }
            catch (SocketException) { socket.Dispose(); }
            catch (IOException) { socket.Dispose(); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new IOException();
    }

    private static async Task<bool> OpenTunnelAsync(Stream proxy, IPEndPoint target, CancellationToken token)
    {
        // CONNECT takes the approved IP. SocketsHttpHandler still performs TLS with the original host name.
        await proxy.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n"), token);
        var bytes = new byte[8192];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await proxy.ReadAsync(bytes.AsMemory(count), token);
            if (read == 0) return false;
            count += read;
            var end = bytes.AsSpan(0, count).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            if (end + 4 != count) return false;
            var firstLine = bytes.AsSpan(0, count).IndexOf("\r\n"u8);
            var status = Encoding.ASCII.GetString(bytes, 0, firstLine).Split(' ', 3);
            return status.Length >= 2 && status[0] is "HTTP/1.0" or "HTTP/1.1" && status[1] == "200";
        }
        return false;
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            var (a, b, c) = (bytes[0], bytes[1], bytes[2]);
            return a is > 0 and < 224 and not (10 or 127) &&
                !(a == 100 && b is >= 64 and <= 127 || a == 169 && b == 254 || a == 172 && b is >= 16 and <= 31 ||
                  a == 192 && (b == 168 || b == 0 && c is 0 or 2 || b == 88 && c == 99) ||
                  a == 198 && (b is 18 or 19 || b == 51 && c == 100) || a == 203 && b == 0 && c == 113);
        }
        return (bytes[0] & 0xe0) == 0x20 &&
            !(bytes[0] == 0x20 && (bytes[1] == 0x02 || bytes[1] == 0x01 && (bytes[2] < 2 || bytes[2] == 0x0d && bytes[3] == 0xb8)) ||
              bytes[0] == 0x3f && bytes[1] == 0xff && bytes[2] < 0x10);
    }

    public void Dispose()
    {
        _client.Dispose();
        _downloads.Dispose();
    }
}
