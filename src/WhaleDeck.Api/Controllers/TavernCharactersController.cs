using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/characters")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(2 * 1024 * 1024)]
public sealed class TavernCharactersController(TavernCharacters characters, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet("access")]
    public async Task<IActionResult> Access(CancellationToken token) =>
        Ok(new { allowed = await characters.CanUseAsync((await identity.ReadAsync(HttpContext)).Actor, token) });

    [HttpGet]
    public async Task<TavernCharacterPage> List(
        [FromQuery] string? search = null, [FromQuery] int offset = 0, [FromQuery] int take = 30,
        CancellationToken token = default) =>
        await characters.ListAsync((await identity.ReadAsync(HttpContext)).Actor, search, offset, take, token);

    [HttpGet("{id:guid}")]
    public async Task<TavernCharacter> Get(Guid id, CancellationToken token) =>
        await characters.GetAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPut("{id:guid}"), Consumes("application/json")]
    public async Task<ActionResult<TavernCharacter>> Save(Guid id, SaveTavernCharacter command, CancellationToken token)
    {
        var saved = await characters.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
        if (command.ExpectedVersion == 0) return CreatedAtAction(nameof(Get), new { id }, saved);
        return Ok(saved);
    }

    [HttpPost("{id:guid}/copies"), Consumes("application/json")]
    public async Task<ActionResult<TavernCharacter>> Copy(Guid id, CopyTavernCharacter command, CancellationToken token)
    {
        var copy = await characters.CopyAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
        return CreatedAtAction(nameof(Get), new { id = copy.Id }, copy);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] long expectedVersion, CancellationToken token)
    {
        await characters.DeleteAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token);
        return NoContent();
    }
}
