using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Development;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{id:guid}/ide")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class WorkspaceIdeController(WorkspaceIdeRoutes routes, WorkspaceIdeHandoff handoff,
    WorkspaceSessions sessions, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpPost("launch")]
    public async Task<ActionResult<WorkspaceIdeLaunch>> Launch(Guid id, CancellationToken token)
    {
        if (routes.PanelOrigin is not { } origin || routes.ForWorkspace(id) is not { } target) return NotFound();
        if (!WorkspaceIdeRoutes.IsOrigin(Request, origin)) return Forbid();
        var login = await identity.ReadAsync(HttpContext);
        try
        {
            var grant = await sessions.IssueAsync(login.Actor, target, token);
            return Ok(handoff.Create(target, grant, login.Key));
        }
        catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_LIMIT")
        {
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "The workspace session budget is exhausted.");
        }
    }
}
