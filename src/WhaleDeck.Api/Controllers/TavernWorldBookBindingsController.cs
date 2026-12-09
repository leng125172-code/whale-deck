using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/worldbooks/bindings/{scope}/{target:guid}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(8192)]
public sealed class TavernWorldBookBindingsController(TavernWorldBookBindings bindings, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernWorldBookBinding> Read(string scope, Guid target, CancellationToken token) =>
        await bindings.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, scope, target, token);

    [HttpPut, Consumes("application/json")]
    public async Task<TavernWorldBookBinding> Save(string scope, Guid target, SaveTavernWorldBookBinding command, CancellationToken token) =>
        await bindings.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, scope, target, command, token);
}
