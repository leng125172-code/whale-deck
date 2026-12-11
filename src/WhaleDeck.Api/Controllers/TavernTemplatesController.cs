using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/templates")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(2 * 1024 * 1024)]
public sealed class TavernTemplatesController(TavernTemplateSettingsService settings, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernTemplateSettings> Read(CancellationToken token) =>
        await settings.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);
    [HttpPut, Consumes("application/json")]
    public async Task<TavernTemplateSettings> Save(SaveTavernTemplateSettings command, CancellationToken token) =>
        await settings.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
}
