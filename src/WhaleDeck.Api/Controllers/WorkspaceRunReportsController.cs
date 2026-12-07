using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize]
[Route("api/v1/development/workspaces/{workspaceId:guid}/runs/{runId:guid}/report")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkspaceRunReportsController(WorkspaceRunReportDownloads downloads, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet("{format}")]
    public async Task<IActionResult> Download(Guid workspaceId, Guid runId, string format, CancellationToken cancellationToken)
    {
        var fetchSite = Request.Headers["Sec-Fetch-Site"];
        if ((fetchSite.Count != 0 && (fetchSite.Count != 1 || fetchSite[0] is not ("same-origin" or "none"))) ||
            (Request.Headers.ContainsKey("Origin") && !SameOriginWriteProtection.IsSameOrigin(Request)))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (Request.Query.Count != 0 || workspaceId == Guid.Empty || runId == Guid.Empty)
            return BadRequest();
        var reportFormat = format switch
        {
            "json" => (WorkspaceReportFormat.Json, "application/json; charset=utf-8", ".json"),
            "markdown" => (WorkspaceReportFormat.Markdown, "text/markdown; charset=utf-8", ".md"),
            "diagnostics" => (WorkspaceReportFormat.Diagnostics, "application/zip", "-diagnostics.zip"),
            _ => ((WorkspaceReportFormat, string, string)?)null
        };
        if (reportFormat is not { } export) return NotFound();

        var actor = (await identity.ReadAsync(HttpContext)).Actor;
        var (selected, mimeType, suffix) = export;
        var result = await downloads.ReadAsync(actor, workspaceId, runId, selected, cancellationToken);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["X-Content-SHA256"] = result.Sha256;
        return File(result.Content, mimeType, $"workspace-run-{runId:D}{suffix}", enableRangeProcessing: false);
    }
}
