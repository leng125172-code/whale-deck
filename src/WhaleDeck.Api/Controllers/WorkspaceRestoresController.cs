using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{id:guid}/archives/{archiveId:guid}/restores")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class WorkspaceRestoresController(WorkspaceRestores restores, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<WorkspaceRestoreView?> Current(Guid id, Guid archiveId, CancellationToken token) =>
        await restores.FindAsync((await identity.ReadAsync(HttpContext)).Actor, id, archiveId, null, token);

    [HttpGet("{taskId:guid}")]
    public async Task<WorkspaceRestoreView?> Get(Guid id, Guid archiveId, Guid taskId, CancellationToken token) =>
        await restores.FindAsync((await identity.ReadAsync(HttpContext)).Actor, id, archiveId, taskId, token);

    [HttpPost, Consumes("application/json")]
    public async Task<ActionResult<WorkspaceRestoreView>> Begin(Guid id, Guid archiveId, WorkspaceRestoreBegin input,
        CancellationToken token)
    {
        var header = Request.Headers["Idempotency-Key"];
        if (header.Count != 1 || !Guid.TryParseExact(header[0], "D", out var key) || key.ToString("D") != header[0])
            return BadRequest();
        var view = await restores.BeginAsync((await identity.ReadAsync(HttpContext)).Actor, id, archiveId, key, input, token);
        return AcceptedAtAction(nameof(Get), new { id, archiveId, taskId = view.TaskId }, view);
    }

    [HttpPost("{taskId:guid}/control"), Consumes("application/json")]
    public async Task<ActionResult<WorkspaceRestoreView>> Control(Guid id, Guid archiveId, Guid taskId,
        WorkspaceRestoreControl input, CancellationToken token)
    {
        var view = await restores.ControlAsync((await identity.ReadAsync(HttpContext)).Actor, id, archiveId, taskId, input, token);
        return AcceptedAtAction(nameof(Get), new { id, archiveId, taskId }, view);
    }
}
