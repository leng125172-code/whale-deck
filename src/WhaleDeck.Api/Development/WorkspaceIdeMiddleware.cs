using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed class WorkspaceIdeMiddleware(RequestDelegate next, WorkspaceIdeRoutes routes,
    WorkspaceIdeHandoff handoff, WorkspaceIdeProxy proxy, IServiceScopeFactory scopes, TimeProvider clock)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var host = request.Host.Host.TrimEnd('.');
        var target = routes.ForHost(host);
        if (target is null)
        {
            // The dedicated Gateway virtual host must never reach panel API
            // routes when registration is missing. The marker only denies access.
            if (routes.IsWorkspaceHost(host) || request.Headers.ContainsKey("X-WhaleDeck-Workspace-Ingress"))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next(context);
            return;
        }

        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        if (target.Kind == "preview")
            response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        if (!WorkspaceIdeRoutes.IsOrigin(request, target.Origin))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        try
        {
            if (request.Path.StartsWithSegments(WorkspaceLocalIdeIngress.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (target.Kind != "ide" || routes.ForLocalIde(target.WorkspaceId) is not { } desktop || desktop.Origin != target.Origin)
                    Reject(context, StatusCodes.Status404NotFound);
                else
                    await context.RequestServices.GetRequiredService<WorkspaceLocalIdeIngress>().InvokeAsync(context, desktop);
            }
            else if (request.Path == WorkspaceIdeRoutes.RedeemPath)
                await RedeemAsync(context, target);
            else
                await RelayAsync(context, target);
        }
        catch (UnauthorizedAccessException)
        {
            Reject(context, StatusCodes.Status403Forbidden);
        }
        catch (KeyNotFoundException)
        {
            Reject(context, StatusCodes.Status403Forbidden);
        }
        catch (InvalidOperationException error) when (error.Message is
            "WORKSPACE_SESSION_TICKET_USED_OR_EXPIRED" or "WORKSPACE_SESSION_RUN_UNAVAILABLE" or
            "WORKSPACE_LIFECYCLE_INACTIVE" or "WORKSPACE_LIFECYCLE_SNAPSHOT_CHANGED")
        {
            Reject(context, StatusCodes.Status403Forbidden);
        }
        catch (InvalidDataException)
        {
            Reject(context, StatusCodes.Status400BadRequest);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Net.WebSockets.WebSocketException)
        {
            Reject(context, StatusCodes.Status502BadGateway);
        }
        catch (OperationCanceledException)
        {
            Reject(context, StatusCodes.Status403Forbidden);
        }
        catch (Exception)
        {
            Reject(context, StatusCodes.Status503ServiceUnavailable);
        }
    }

    private async Task RedeemAsync(HttpContext context, WorkspaceSessionTarget target)
    {
        var request = context.Request;
        var token = context.RequestAborted;
        if (!HttpMethods.IsPost(request.Method) || !OriginMatches(request, routes.PanelOrigin!) ||
            request.QueryString.HasValue ||
            !string.Equals(request.ContentType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
            request.ContentLength is not (> 0 and <= 8192))
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }

        var reader = new FormReader(request.Body) { KeyLengthLimit = 32, ValueLengthLimit = 4096, ValueCountLimit = 1 };
        var form = await reader.ReadFormAsync(token);
        var credentials = form.TryGetValue("handoff", out var field) && field.Count == 1
            ? handoff.ReadHandoff(field[0], target) : null;
        if (credentials is null)
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }

        var identity = context.RequestServices.GetRequiredService<TerminalCookieIdentity>();
        var login = await identity.ReadAsync(context, credentials.LoginKey).WaitAsync(token);
        var sessions = context.RequestServices.GetRequiredService<WorkspaceSessions>();
        // The POST originates at the authenticated panel, while the receiving
        // host/scheme above proves the IDE origin bound to the one-time grant.
        var lease = await sessions.ClaimAsync(login.Actor, target, target.Origin,
            credentials.SessionId, credentials.Ticket, token);
        var response = context.Response;
        response.Cookies.Append(WorkspaceIdeRoutes.CookieFor(target), handoff.CreateCookie(credentials, lease),
            new CookieOptions { Path = "/", HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Expires = lease.ExpiresAtUtc });
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'sha256-" +
            Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("location.replace('/')"u8)) +
            "'; base-uri 'none'; frame-ancestors 'none'";
        // Navigate from a document on the IDE origin so Strict cookies are
        // available even when the panel and IDE use different sites.
        var title = target.Kind == "preview" ? "Workspace preview" : "Workspace IDE";
        await response.WriteAsync($"<!doctype html><meta charset=utf-8><title>{title}</title>" +
            $"<script>location.replace('/')</script><a href='/'>Open {title}</a>", token);
    }

    private async Task RelayAsync(HttpContext context, WorkspaceSessionTarget target)
    {
        var request = context.Request;
        var isUpgrade = context.WebSockets.IsWebSocketRequest;
        var preview = target.Kind == "preview";
        var readOnly = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        var write = HttpMethods.IsPost(request.Method) || preview &&
            (HttpMethods.IsPut(request.Method) || HttpMethods.IsPatch(request.Method) || HttpMethods.IsDelete(request.Method));
        // Kestrel represents an HTTP/2 WebSocket as an extended CONNECT.
        // Only its validated WebSocket feature may bypass the HTTP verb list.
        if ((!isUpgrade && !readOnly && !write) ||
            ((isUpgrade || !readOnly || request.Headers.Origin.Count > 0) && !OriginMatches(request, target.Origin)) ||
            request.Headers["Sec-Fetch-Site"].Any(value => value is "cross-site" or "same-site") ||
            (preview ? RequestsServiceWorker(request) : IsIdePortProxy(request)))
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }

        var browser = handoff.ReadCookie(request.Cookies[WorkspaceIdeRoutes.CookieFor(target)], target);
        if (browser is null)
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }

        // HTTP bodies for IDE endpoints are bounded and all writes require
        // the dedicated origin. Shell and editor data travel through WS.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            body.MaxRequestBodySize = 1024 * 1024;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var lease = await RenewAsync(context, target, browser, lifetime.Token);
        if (lease is null)
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }

        var remaining = lease.ExpiresAtUtc - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            Reject(context, StatusCodes.Status403Forbidden);
            return;
        }
        lifetime.CancelAfter(remaining);
        var monitor = RecheckAsync(context, target, browser, lifetime);
        try
        {
            if (isUpgrade) await proxy.WebSocketAsync(context, target, lifetime.Token);
            else await proxy.HttpAsync(context, target, lifetime.Token);
        }
        finally
        {
            await lifetime.CancelAsync();
            await monitor;
        }
    }

    private async Task<WorkspaceSessionLease?> RenewAsync(HttpContext context, WorkspaceSessionTarget target,
        WorkspaceIdeHandoff.Browser browser, CancellationToken token)
    {
        if (!routes.IsCurrent(target)) return null;
        await using var scope = scopes.CreateAsyncScope();
        var login = await scope.ServiceProvider.GetRequiredService<TerminalCookieIdentity>().ReadAsync(context, browser.LoginKey).WaitAsync(token);
        var sessions = scope.ServiceProvider.GetRequiredService<WorkspaceSessions>();
        return await sessions.RenewAsync(login.Actor, target, target.Origin, browser.SessionId, token);
    }

    private async Task RecheckAsync(HttpContext context, WorkspaceSessionTarget target,
        WorkspaceIdeHandoff.Browser browser, CancellationTokenSource lifetime)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), clock, lifetime.Token);
                using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                check.CancelAfter(TimeSpan.FromSeconds(5));
                if (await RenewAsync(context, target, browser, check.Token) is null) break;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        catch (Exception)
        {
            // Indeterminate live authority terminates the relay. Exception
            // details can contain an upstream path or authentication data.
        }
        await lifetime.CancelAsync();
    }

    private static bool OriginMatches(HttpRequest request, string origin) =>
        request.Headers.Origin.Count == 1 && request.Headers.Origin[0] == origin;

    private static bool IsIdePortProxy(HttpRequest request) =>
        request.Path.StartsWithSegments("/proxy", StringComparison.OrdinalIgnoreCase) ||
        request.Path.StartsWithSegments("/absproxy", StringComparison.OrdinalIgnoreCase);

    // A preview worker must not persist in the browser and answer protected
    // URLs after the workspace lease has been revoked or a service replaced.
    private static bool RequestsServiceWorker(HttpRequest request) => request.Headers.ContainsKey("Service-Worker") ||
        request.Headers["Sec-Fetch-Dest"].Any(value => string.Equals(value, "serviceworker", StringComparison.OrdinalIgnoreCase));

    private static void Reject(HttpContext context, int status)
    {
        if (context.Response.HasStarted) context.Abort();
        else context.Response.StatusCode = status;
    }
}
