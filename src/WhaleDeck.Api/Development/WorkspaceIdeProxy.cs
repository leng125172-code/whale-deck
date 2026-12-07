using System.Net;
using System.Net.WebSockets;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

/// <summary>HTTP and WebSocket relay to a registered workspace Unix socket.</summary>
public sealed class WorkspaceIdeProxy
{
    private static readonly string[] ForwardRequestHeaders =
        ["Accept", "Accept-Language", "Content-Type", "Range", "User-Agent"];
    private static readonly string[] ForwardResponseHeaders =
        ["Content-Type", "Content-Length", "Content-Encoding", "Content-Language",
         "Content-Disposition", "Content-Security-Policy", "Content-Range", "Accept-Ranges", "Service-Worker-Allowed"];

    public async Task HttpAsync(HttpContext context, WorkspaceSessionTarget target, CancellationToken token,
        Guid? desktopSession = null)
    {
        using var transport = CreateTransport(target);
        using var upstream = new HttpRequestMessage(new HttpMethod(context.Request.Method), UpstreamUri(context.Request, false))
        {
            Version = HttpVersion.Version11,
            Headers = { Host = new Uri(target.Origin).Authority }
        };
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            upstream.Content = new StreamContent(context.Request.Body);
        foreach (var name in ForwardRequestHeaders)
        {
            if (!context.Request.Headers.TryGetValue(name, out var values)) continue;
            if (!upstream.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
                upstream.Content?.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
        }
        upstream.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        if (desktopSession is { } session)
            upstream.Headers.TryAddWithoutValidation("X-WhaleDeck-Desktop-Session", session.ToString("D"));
        if (context.Request.Headers.Origin.Count == 1)
            upstream.Headers.TryAddWithoutValidation("Origin", target.Origin);

        using var response = await transport.SendAsync(upstream, token);
        var downstream = context.Response;
        if (response.Headers.Location is { } location)
        {
            if (!Uri.TryCreate(new Uri(target.Origin), location.OriginalString, out var redirect) ||
                redirect.GetLeftPart(UriPartial.Authority) != target.Origin || redirect.UserInfo.Length > 0)
            {
                downstream.StatusCode = StatusCodes.Status502BadGateway;
                return;
            }
            downstream.Headers.Location = redirect.AbsoluteUri;
        }

        downstream.StatusCode = (int)response.StatusCode;
        foreach (var name in ForwardResponseHeaders)
        {
            if (response.Headers.TryGetValues(name, out var header) || response.Content.Headers.TryGetValues(name, out header))
                downstream.Headers[name] = header.ToArray();
        }
        if (target.Kind == "preview") downstream.Headers.Append("Content-Security-Policy", "frame-ancestors 'none'");
        if (!HttpMethods.IsHead(context.Request.Method) && response.StatusCode is not (HttpStatusCode.NotModified or HttpStatusCode.NoContent))
            await response.Content.CopyToAsync(downstream.Body, token);
    }

    public async Task WebSocketAsync(HttpContext context, WorkspaceSessionTarget target, CancellationToken token)
    {
        using var upstream = new ClientWebSocket();
        upstream.Options.SetRequestHeader("Host", new Uri(target.Origin).Authority);
        upstream.Options.SetRequestHeader("Origin", target.Origin);
        foreach (var subProtocol in context.WebSockets.WebSocketRequestedProtocols) upstream.Options.AddSubProtocol(subProtocol);

        using var transport = CreateTransport(target);
        await upstream.ConnectAsync(UpstreamUri(context.Request, true), transport, token);
        using var downstream = await context.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol);
        using var relay = CancellationTokenSource.CreateLinkedTokenSource(token);
        var input = CopyAsync(downstream, upstream, relay.Token);
        var output = CopyAsync(upstream, downstream, relay.Token);
        await Task.WhenAny(input, output);
        await relay.CancelAsync();
        upstream.Abort();
        downstream.Abort();
        await Task.WhenAll(input, output);
    }

    private static async Task CopyAsync(WebSocket source, WebSocket target, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var received = await source.ReceiveAsync(buffer.AsMemory(), token);
                if (received.MessageType == WebSocketMessageType.Close) return;
                await target.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (WebSocketException) when (token.IsCancellationRequested) { }
    }

    private static Uri UpstreamUri(HttpRequest request, bool socket) =>
        new((socket ? "ws" : "http") + "://localhost" + request.Path.ToUriComponent() + request.QueryString.ToUriComponent(), UriKind.Absolute);

    private static HttpMessageInvoker CreateTransport(WorkspaceSessionTarget target) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        ConnectCallback = (_, token) => WorkspaceIdeSocket.ConnectAsync(target, token)
    });
}
