using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/personas")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(512 * 1024)]
public sealed class TavernPersonasController(TavernPersonas personas, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernPersonaSettings> Read(CancellationToken token) =>
        await personas.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpPut, Consumes("application/json")]
    public async Task<TavernPersonaSettings> Save(SaveTavernPersonas command, CancellationToken token) =>
        await personas.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
}
