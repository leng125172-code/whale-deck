using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Api.Development;

public sealed class WorkspaceLocalIdeIngress(WorkspaceLocalIdeCredentials credentials, TerminalCookieIdentity identity,
    WorkspaceSessions sessions, WorkspaceIdeProxy proxy, TimeProvider clock)
{
    public const string Prefix = "/.well-known/whaledeck/local-ide";
    private const string Redeem = Prefix + "/redeem";
    private const string Files = Prefix + "/files";
    private const string Debug = Prefix + "/debug";
    private const string Status = Prefix + "/status";
    private const string Close = Prefix + "/close";
    private const string TestRuns = Prefix + "/test-runs";
    private const string TestReport = Prefix + "/test-report";

    public async Task InvokeAsync(HttpContext context, WorkspaceSessionTarget target)
    {
        var request = context.Request;
        var path = request.Path.Value;
        var cancellation = context.RequestAborted;
        var response = context.Response;
        var bodyLimit = path switch { Files => 1024 * 1024, Debug => 256 * 1024, TestRuns or TestReport => 1024, _ => 8192 };
        if (path is not (Redeem or Files or Debug or Status or Close or TestRuns or TestReport) || !HttpMethods.IsPost(request.Method) ||
            request.QueryString.HasValue || request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Cookie") ||
            request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers.ContainsKey("Content-Encoding") ||
            request.ContentLength is not > 0 || request.ContentLength > bodyLimit ||
            !string.Equals(request.ContentType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = bodyLimit;

        if (path == Redeem)
        {
            RedeemBody? input;
            try { input = await request.ReadFromJsonAsync<RedeemBody>(cancellation); }
            catch (JsonException) { throw new InvalidDataException("WORKSPACE_IDE_PAIRING_INVALID"); }
            if (request.Headers.ContainsKey("Authorization") || input is null ||
                credentials.ReadPairing(input.PairingCode, input.Verifier, target) is not { } pairing)
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var issuer = await identity.ReadAsync(context, pairing.LoginKey).WaitAsync(cancellation);
            var lease = await sessions.ClaimAsync(issuer.Actor, target, target.Origin, pairing.SessionId, pairing.Ticket, cancellation);
            await response.WriteAsJsonAsync(credentials.CreateAccess(pairing, lease), cancellation);
            return;
        }

        var header = request.Headers.Authorization;
        if (header.Count != 1 || header[0] is not { Length: > 7 and <= 4103 } bearer ||
            !bearer.StartsWith("Bearer ", StringComparison.Ordinal) ||
            credentials.ReadAccess(bearer[7..], target) is not { } access)
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var login = await identity.ReadAsync(context, access.LoginKey).WaitAsync(cancellation);
        if (path == Close)
        {
            await sessions.CloseAsync(login.Actor, target.WorkspaceId, access.SessionId, WorkspaceSessions.Closed, cancellation);
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        var current = await sessions.RenewAsync(login.Actor, target, target.Origin, access.SessionId, cancellation);
        if (current is null || current.LeaseUntilUtc <= clock.GetUtcNow())
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (path == Status)
        {
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var remaining = current.LeaseUntilUtc - clock.GetUtcNow();
        operation.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 0, 12000)));
        if (path is TestRuns or TestReport)
        {
            object result;
            try { result = await ReadTestsAsync(context, login.Actor, target.WorkspaceId, path, operation.Token); }
            catch (KeyNotFoundException)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            var renewed = await sessions.RenewAsync(login.Actor, target, target.Origin, access.SessionId, operation.Token);
            var routes = context.RequestServices.GetRequiredService<WorkspaceIdeRoutes>();
            if (renewed is null || renewed.LeaseUntilUtc <= clock.GetUtcNow() || access.ExpiresAtUtc <= clock.GetUtcNow() ||
                routes.ForLocalIde(target.WorkspaceId) != target)
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await response.WriteAsJsonAsync(result, operation.Token);
            return;
        }
        await proxy.HttpAsync(context, target, operation.Token, path == Debug ? access.SessionId : null);
    }

    private static async Task<object> ReadTestsAsync(HttpContext context, TerminalActor actor,
        Guid workspaceId, string path, CancellationToken cancellation)
    {
        var runs = context.RequestServices.GetRequiredService<WorkspaceRuns>();
        try
        {
            if (path == TestRuns)
            {
                var input = await context.Request.ReadFromJsonAsync<TestRunsBody>(cancellation);
                if (input is null || input.After == Guid.Empty) throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
                return await runs.ListAsync(actor, workspaceId, input.After, 30, cancellation, testsOnly: true);
            }
            var report = await context.Request.ReadFromJsonAsync<TestReportBody>(cancellation);
            if (report is null || report.RunId == Guid.Empty) throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
            _ = await runs.GetAsync(actor, workspaceId, report.RunId, cancellation, testsOnly: true);
            var downloads = context.RequestServices.GetRequiredService<WorkspaceRunReportDownloads>();
            return await downloads.ReadAsync(actor, workspaceId, report.RunId, WorkspaceReportFormat.Json, cancellation);
        }
        catch (JsonException) { throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID"); }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record RedeemBody(string? PairingCode, string? Verifier);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestRunsBody(Guid? After = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestReportBody(Guid RunId);
}
