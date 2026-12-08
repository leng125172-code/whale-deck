using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Authorize(Policy = "Administrator")]
[Route("api/v1/security/release-audits")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReleaseAuditsController(IReleaseAuditCatalog catalog, IReleaseAuditReadAudit audit) : ControllerBase
{
    [HttpPost("scans")]
    public async Task<IActionResult> Scan(
        [FromBody] ScanRequest request, [FromServices] OperationService operations, CancellationToken cancellationToken)
    {
        var idempotencyKey = Request.Headers["Idempotency-Key"].FirstOrDefault() ?? request.IdempotencyKey;
        var job = await operations.EnqueueReleaseAuditScanAsync(
            User.RequireSubject(), HttpContext.TraceIdentifier, request.ReleaseSha256, idempotencyKey, cancellationToken);
        return AcceptedAtAction(nameof(JobsController.Get), "Jobs", new { id = job.Id }, job);
    }

    public sealed record ScanRequest(string ReleaseSha256, string IdempotencyKey);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int take = 30, CancellationToken cancellationToken = default)
    {
        if (!IsPanelRead()) return StatusCode(StatusCodes.Status403Forbidden);
        return Ok(await catalog.ListAsync(take, cancellationToken));
    }

    [HttpGet("{reportSha256}")]
    public async Task<IActionResult> Read(string reportSha256, CancellationToken cancellationToken)
    {
        if (!IsPanelRead()) return StatusCode(StatusCodes.Status403Forbidden);
        var report = await catalog.ReadAsync(reportSha256, cancellationToken);
        return report is null ? NotFound() : Ok(report);
    }

    [HttpGet("{reportSha256}/download")]
    public async Task<IActionResult> Download(string reportSha256, CancellationToken cancellationToken)
    {
        if (!IsPanelRead()) return StatusCode(StatusCodes.Status403Forbidden);
        var subject = User.RequireSubject();
        var report = await catalog.OpenAsync(reportSha256, cancellationToken);
        if (report is null) return NotFound();
        try
        {
            await audit.RecordDownloadAsync(subject, HttpContext.TraceIdentifier, HttpContext.Connection.RemoteIpAddress?.ToString(),
                report.Report, cancellationToken);
        }
        catch
        {
            await report.Content.DisposeAsync();
            throw;
        }
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["X-Content-SHA256"] = report.Report.ReportSha256;
        return File(report.Content, "application/zip", $"release-audit-{report.Report.ReportSha256}.zip",
            enableRangeProcessing: false);
    }

    private bool IsPanelRead()
    {
        var fetchSite = Request.Headers["Sec-Fetch-Site"];
        return (fetchSite.Count == 0 || fetchSite.Count == 1 && (fetchSite[0] is "same-origin" or "none")) &&
            (!Request.Headers.ContainsKey("Origin") || SameOriginWriteProtection.IsSameOrigin(Request));
    }
}
