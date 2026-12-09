using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/worldbooks")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(2 * TavernWorldBooks.MaximumBytes)]
public sealed class TavernWorldBooksController(TavernWorldBooks books, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernWorldBookPage> List([FromQuery] string? search, [FromQuery] int offset = 0, [FromQuery] int take = 30, CancellationToken token = default) =>
        await books.ListAsync((await identity.ReadAsync(HttpContext)).Actor, search, offset, take, token);

    [HttpPost("tag-references/resolve"), Consumes("application/json"), RequestSizeLimit(16384)]
    public async Task<TavernWorldTagReference[]> ResolveTags([FromBody] Guid[] ids, CancellationToken token) =>
        await books.ResolveTagReferencesAsync((await identity.ReadAsync(HttpContext)).Actor, ids, token);

    [HttpPost("character-references/resolve"), Consumes("application/json"), RequestSizeLimit(16384)]
    public async Task<TavernWorldCharacterReference[]> ResolveCharacters([FromBody] Guid[] ids, CancellationToken token) =>
        await books.ResolveCharacterReferencesAsync((await identity.ReadAsync(HttpContext)).Actor, ids, token);

    [HttpGet("{id:guid}")]
    public async Task<TavernWorldBook> Read(Guid id, CancellationToken token) =>
        await books.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPut("{id:guid}"), Consumes("application/json")]
    public async Task<TavernWorldBook> Save(Guid id, SaveTavernWorldBook command, CancellationToken token) =>
        await books.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpPut("{id:guid}/import"), Consumes("application/json"), RequestSizeLimit(TavernWorldBooks.MaximumBytes)]
    public async Task<TavernWorldBook> Import(Guid id, [FromQuery] long expectedVersion, [FromQuery] string? name, CancellationToken token) =>
        await books.ImportAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, name, Request.Body, token);

    [HttpGet("{id:guid}/export")]
    public async Task<FileContentResult> Export(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        File(await books.ExportAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token),
            "application/json; charset=utf-8", $"whaledeck-worldbook-{id:D}.json");

    [HttpDelete("{id:guid}"), RequestSizeLimit(4096)]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] long expectedVersion, CancellationToken token)
    {
        await books.DeleteAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token);
        return NoContent();
    }
}
