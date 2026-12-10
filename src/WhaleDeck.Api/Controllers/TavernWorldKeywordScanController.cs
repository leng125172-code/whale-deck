using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/ai/conversations/{id:guid}/worldbook-scan")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TavernWorldKeywordScanController(TavernWorldKeywordScan scan, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernWorldKeywordScanResult> Inspect(Guid id, [FromQuery] long expectedVersion,
        [FromQuery] int offset = 0, [FromQuery] int take = 30, [FromQuery] string? snapshot = null,
        [FromQuery] Guid? personaId = null, [FromQuery] long? personaSettingsVersion = null,
        [FromQuery] string generationMode = "normal", [FromQuery] string? timeZoneId = null,
        [FromQuery] string? locale = null, CancellationToken token = default) =>
        await scan.InspectAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion,
            personaSettingsVersion.HasValue ? new(personaId, personaSettingsVersion.Value) : personaId.HasValue
                ? throw new ArgumentException("TAVERN_PERSONA_INVALID") : null,
            offset, take, snapshot, token, generationMode, new(timeZoneId, locale));
}
