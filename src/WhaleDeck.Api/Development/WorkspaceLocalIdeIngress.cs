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
    private const string TestOptions = Prefix + "/test-options";
    private const string TestStart = Prefix + "/test-start";
    private const string TestCancel = Prefix + "/test-cancel";

    public async Task InvokeAsync(HttpContext context, WorkspaceSessionTarget target)
    {
        var request = context.Request;
        var path = request.Path.Value;
        var cancellation = context.RequestAborted;
        var response = context.Response;
        var testing = path is TestRuns or TestReport or TestOptions or TestStart or TestCancel;
        var bodyLimit = path switch { Files => 1024 * 1024, Debug => 256 * 1024, _ => testing ? 1024 : 8192 };
        if ((!testing && path is not (Redeem or Files or Debug or Status or Close)) || !HttpMethods.IsPost(request.Method) ||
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
        if (testing)
        {
            object result;
            var status = StatusCodes.Status200OK;
            try
            {
                result = await HandleTestsAsync(context, login.Actor,
                    new(target, access.SessionId, access.ExpiresAtUtc), path!, operation.Token);
            }
            catch (KeyNotFoundException)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            catch (InvalidOperationException error) when (error.Message is "WORKSPACE_RUN_ALREADY_PENDING" or
                     "WORKSPACE_RUN_KEY_CONFLICT" or "WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED" or "WORKSPACE_RUN_RUNTIME_UNAVAILABLE")
            {
                status = StatusCodes.Status409Conflict;
                result = new { code = error.Message };
            }
            var renewed = await sessions.RenewAsync(login.Actor, target, target.Origin, access.SessionId, operation.Token);
            var routes = context.RequestServices.GetRequiredService<WorkspaceIdeRoutes>();
            if (renewed is null || renewed.LeaseUntilUtc <= clock.GetUtcNow() || access.ExpiresAtUtc <= clock.GetUtcNow() ||
                routes.ForLocalIde(target.WorkspaceId) != target)
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            response.StatusCode = status;
            await response.WriteAsJsonAsync(result, operation.Token);
            return;
        }
        await proxy.HttpAsync(context, target, operation.Token, path == Debug ? access.SessionId : null);
    }

    private static async Task<object> HandleTestsAsync(HttpContext context, TerminalActor actor,
        WorkspaceDesktopTestSession desktop, string path, CancellationToken cancellation)
    {
        var runs = context.RequestServices.GetRequiredService<WorkspaceRuns>();
        var workspaceId = desktop.Target.WorkspaceId;
        try
        {
            if (path == TestRuns)
            {
                var input = await context.Request.ReadFromJsonAsync<TestRunsBody>(cancellation);
                if (input is null || input.After == Guid.Empty) throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
                return await runs.ListAsync(actor, workspaceId, input.After, 30, cancellation,
                    testsOnly: true, activeOnly: input.ActiveOnly);
            }
            if (path == TestOptions)
            {
                if (await context.Request.ReadFromJsonAsync<TestOptionsBody>(cancellation) is null)
                    throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
                return new { runtimes = await runs.ListDesktopTestRuntimesAsync(actor, workspaceId, cancellation) };
            }
            if (path == TestStart)
            {
                var start = await context.Request.ReadFromJsonAsync<TestStartBody>(cancellation);
                if (start?.Runtime is not ("node" or "dotnet") || start.IdempotencyKey == Guid.Empty)
                    throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
                return await runs.EnqueueDesktopTestAsync(actor, desktop, start.IdempotencyKey, start.Runtime, cancellation);
            }
            var run = await context.Request.ReadFromJsonAsync<TestRunBody>(cancellation);
            if (run is null || run.RunId == Guid.Empty) throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID");
            if (path == TestCancel) return await runs.CancelDesktopTestAsync(actor, desktop, run.RunId, cancellation);
            _ = await runs.GetAsync(actor, workspaceId, run.RunId, cancellation, testsOnly: true);
            var downloads = context.RequestServices.GetRequiredService<WorkspaceRunReportDownloads>();
            return await downloads.ReadAsync(actor, workspaceId, run.RunId, WorkspaceReportFormat.Json, cancellation);
        }
        catch (JsonException) { throw new InvalidDataException("WORKSPACE_TEST_REQUEST_INVALID"); }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record RedeemBody(string? PairingCode, string? Verifier);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestRunsBody(Guid? After = null, bool ActiveOnly = false);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestRunBody(Guid RunId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestStartBody(string? Runtime, Guid IdempotencyKey);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestOptionsBody;
}
