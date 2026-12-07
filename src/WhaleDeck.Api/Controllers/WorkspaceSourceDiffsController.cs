using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/development/workspaces/{workspaceId:guid}/source-imports")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkspaceSourceDiffsController(WorkspaceSourceDiffs diffs, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet("{importId:guid}/diff")]
    public Task<ActionResult<WorkspaceSourceDiffPageView>> Read(Guid workspaceId, Guid importId,
        [FromQuery] string planSha256, CancellationToken token, [FromQuery] int offset = 0, [FromQuery] int limit = 50) =>
        ReadAsync((login, refresh) => diffs.ReadAsync(login.Actor, workspaceId, importId, planSha256, offset, limit, refresh, token));

    [HttpPost("{importId:guid}/diff/text"), RequestSizeLimit(12 * 1024)]
    public Task<ActionResult<WorkspaceSourceTextDiffView>> ReadText(Guid workspaceId, Guid importId,
        [FromBody] TextDiffQuery query, CancellationToken token) =>
        ReadAsync((login, refresh) => diffs.ReadTextAsync(login.Actor, workspaceId, importId, query.PlanSha256, query.Path, refresh, token));

    public sealed record TextDiffQuery(string PlanSha256, string Path);

    [HttpPost("{importId:guid}/merge-preview"), RequestSizeLimit(26 * 1024)]
    public Task<ActionResult<WorkspaceSourceMergePreviewView>> PreviewMerge(Guid workspaceId, Guid importId,
        [FromBody] MergePreviewQuery query, CancellationToken token) =>
        ReadAsync((login, refresh) => diffs.PreviewMergeAsync(login.Actor, workspaceId, importId, query.PlanSha256, query.KeepLocal, refresh, token));

    public sealed record MergePreviewQuery(string PlanSha256, string[] KeepLocal);

    [HttpPost("{importId:guid}/publish-merge"), Consumes("application/json"), RequestSizeLimit(26 * 1024)]
    public async Task<ActionResult<WorkspaceSourceView>> PublishMerge(Guid workspaceId, Guid importId,
        [FromBody] MergePublication input, CancellationToken token)
    {
        var result = await ReadAsync((login, refresh) => diffs.ConfirmMergeAsync(login.Actor, workspaceId, importId,
            input.PlanSha256, new(input.MergeSha256, input.KeepLocal), refresh, token), publication: true);
        return result.Result is { } problem ? problem :
            AcceptedAtAction(nameof(WorkspaceSourcesController.Get), "WorkspaceSources", new { workspaceId, importId }, result.Value);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record MergePublication(string PlanSha256, string MergeSha256, string[] KeepLocal);

    private async Task<ActionResult<T>> ReadAsync<T>(Func<TerminalLogin, Func<Task<TerminalActor>>, Task<T>> read, bool publication = false)
    {
        var login = await identity.ReadAsync(HttpContext);
        try
        {
            return await read(login, async () => (await identity.ReadAsync(HttpContext, login.Key)).Actor);
        }
        catch (WorkspaceSourceException error)
        {
            var (status, reason) = error.Failure switch
            {
                WorkspaceSourceFailure.Conflict or WorkspaceSourceFailure.Missing => (409, "CHANGED"),
                WorkspaceSourceFailure.Rejected => (400, publication ? "SELECTION_INVALID" : "QUERY_INVALID"),
                WorkspaceSourceFailure.Integrity => (502, "INCOMPLETE"),
                _ => (503, "UNAVAILABLE")
            };
            var code = "WORKSPACE_SOURCE_" + (publication ? "MERGE_" : "DIFF_") + reason;
            return Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
        }
    }
}
