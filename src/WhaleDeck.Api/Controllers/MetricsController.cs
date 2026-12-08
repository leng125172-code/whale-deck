using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Application.Abstractions;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Authorize(Policy = "Administrator")]
[Route("api/v1/metrics")]
public sealed class MetricsController(IMetricsQuery metrics) : ControllerBase
{
    /// <summary>Read bounded live samples or aggregated 1h/24h/7d history. Missing measurements remain null.</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string[] kinds, [FromQuery] int take = 60, [FromQuery] string window = "live", CancellationToken cancellationToken = default)
    {
        return Ok(await metrics.GetHistoryAsync(kinds, take, cancellationToken, window));
    }

    [HttpGet("containers/{containerId}")]
    public async Task<IActionResult> GetContainerUsage(
        [FromRoute, RegularExpression("[0-9a-f]{64}")] string containerId, CancellationToken cancellationToken)
    {
        return Ok(await metrics.GetHistoryAsync(["container.cpu.utilization", "container.memory.utilization"],
            61, cancellationToken, deviceId: containerId));
    }
}
