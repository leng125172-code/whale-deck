using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/worldbook-scan-settings")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class TavernWorldScanSettingsController(TavernWorldScanSettingsService settings, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernWorldScanSettings> Read(CancellationToken token) =>
        await settings.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpPut, Consumes("application/json")]
    public async Task<TavernWorldScanSettings> Save(SaveTavernWorldScanSettings command, CancellationToken token) =>
        await settings.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
}
