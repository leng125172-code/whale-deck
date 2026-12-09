using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/prompts")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(256 * 1024)]
public sealed class TavernPromptsController(TavernPrompts prompts, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernPromptSettings> Read(CancellationToken token) =>
        await prompts.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpPut, Consumes("application/json")]
    public async Task<TavernPromptSettings> Save(SaveTavernPrompts command, CancellationToken token) =>
        await prompts.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
}
