using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Development;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{id:guid}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class WorkspaceIdeController(WorkspaceIdeRoutes routes, WorkspaceIdeHandoff handoff,
    WorkspaceSessions sessions, TerminalCookieIdentity identity, DevelopmentWorkspaces workspaces) : ControllerBase
{
    [HttpPost("ide/launch")]
    public Task<ActionResult<WorkspaceIdeLaunch>> Launch(Guid id, CancellationToken token) =>
        LaunchAsync(routes.ForWorkspace(id), token);

    [HttpGet("previews")]
    public async Task<ActionResult<WorkspacePreviewStatus[]>> Previews(Guid id, CancellationToken token)
    {
        if (routes.PanelOrigin is not { } origin || !WorkspaceIdeRoutes.IsOrigin(Request, origin)) return Ok(Array.Empty<WorkspacePreviewStatus>());
        var actor = (await identity.ReadAsync(HttpContext)).Actor;
        var workspace = await workspaces.GetAsync(actor, id, token);
        if (workspace.OwnerSubject != actor.Subject) return NotFound();
        return Ok(routes.Previews(id, workspace.State == WorkspaceStorageAllocation.Allocated &&
            workspace.LifecycleState == WorkspaceLifecycle.Active));
    }

    [HttpPost("previews/{service}/launch")]
    public Task<ActionResult<WorkspaceIdeLaunch>> LaunchPreview(Guid id, string service, CancellationToken token) =>
        LaunchAsync(routes.ForPreview(id, service), token);

    private async Task<ActionResult<WorkspaceIdeLaunch>> LaunchAsync(WorkspaceSessionTarget? target, CancellationToken token)
    {
        if (routes.PanelOrigin is not { } origin || target is null) return NotFound();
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
        catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_RUN_UNAVAILABLE")
        {
            return NotFound();
        }
    }
}
