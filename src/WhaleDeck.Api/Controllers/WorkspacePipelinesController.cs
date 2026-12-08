using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{workspaceId:guid}/pipelines")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(16384)]
public sealed class WorkspacePipelinesController(WorkspacePipelines pipelines, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpPost, Consumes("application/json")]
    public async Task<ActionResult<WorkspacePipelineView>> Enqueue(Guid workspaceId, WorkspacePipelineInput input, CancellationToken token)
    {
        var header = Request.Headers["Idempotency-Key"];
        if (header.Count != 1 || !Guid.TryParseExact(header[0], "D", out var key) || key == Guid.Empty || key.ToString("D") != header[0])
            return BadRequest();
        var pipeline = await pipelines.EnqueueAsync((await identity.ReadAsync(HttpContext)).Actor, workspaceId, key, input, token);
        return AcceptedAtAction(nameof(Get), new { workspaceId, pipeline.PipelineId }, pipeline);
    }

    [HttpGet]
    public async Task<WorkspacePipelineView[]> List(Guid workspaceId, CancellationToken token) =>
        await pipelines.ListAsync((await identity.ReadAsync(HttpContext)).Actor, workspaceId, token);

    [HttpGet("{pipelineId:guid}")]
    public async Task<WorkspacePipelineView> Get(Guid workspaceId, Guid pipelineId, CancellationToken token) =>
        await pipelines.GetAsync((await identity.ReadAsync(HttpContext)).Actor, workspaceId, pipelineId, token);

    [HttpPost("{pipelineId:guid}/cancel")]
    public async Task<ActionResult<WorkspacePipelineView>> Cancel(Guid workspaceId, Guid pipelineId, CancellationToken token)
    {
        var pipeline = await pipelines.CancelAsync((await identity.ReadAsync(HttpContext)).Actor, workspaceId, pipelineId, token);
        return AcceptedAtAction(nameof(Get), new { workspaceId, pipelineId }, pipeline);
    }
}
