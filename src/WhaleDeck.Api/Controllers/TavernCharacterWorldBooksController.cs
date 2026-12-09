using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/characters/{id:guid}/embedded-worldbook")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
public sealed class TavernCharacterWorldBooksController(TavernCharacterWorldBooks books, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernEmbeddedWorldBookPreview> Read(Guid id, CancellationToken token) =>
        await books.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPost, Consumes("application/json")]
    public async Task<TavernExtractedWorldBook> Extract(Guid id, ExtractTavernCharacterWorldBook command, CancellationToken token) =>
        await books.ExtractAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
}
