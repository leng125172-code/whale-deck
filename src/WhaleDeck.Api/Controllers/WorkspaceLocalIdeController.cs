using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Development;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{id:guid}/local-ide")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class WorkspaceLocalIdeController(WorkspaceIdeRoutes routes, WorkspaceLocalIdeCredentials credentials,
    WorkspaceSessions sessions, TerminalCookieIdentity identity) : ControllerBase
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PairingRequest(string Challenge);

    [HttpPost("pair")]
    public async Task<ActionResult<WorkspaceLocalIdePairing>> Pair(Guid id, PairingRequest request, CancellationToken token)
    {
        if (routes.PanelOrigin is not { } panel || routes.ForLocalIde(id) is not { } target) return NotFound();
        if (!WorkspaceIdeRoutes.IsOrigin(Request, panel)) return Forbid();
        if (!WorkspaceLocalIdeCredentials.Digest(request.Challenge)) return BadRequest();

        var login = await identity.ReadAsync(HttpContext);
        try
        {
            var grant = await sessions.IssueAsync(login.Actor, target, token);
            return Ok(credentials.Issue(target, grant, login.Key, request.Challenge));
        }
        catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_LIMIT")
        {
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "The workspace session budget is exhausted.");
        }
        catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_RUN_UNAVAILABLE")
        {
            return NotFound();
        }
    }
}
