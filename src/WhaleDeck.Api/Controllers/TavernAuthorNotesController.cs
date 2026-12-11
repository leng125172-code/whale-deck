using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/author-note-defaults")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(512 * 1024)]
public sealed class TavernAuthorNotesController(TavernAuthorNotes notes, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<TavernAuthorNoteSettings> Read(CancellationToken token) =>
        await notes.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpPut, Consumes("application/json")]
    public async Task<TavernAuthorNoteSettings> Save(SaveTavernAuthorNoteSettings command, CancellationToken token) =>
        await notes.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);

    [HttpGet("/api/v1/ai/conversations/{id:guid}/author-note")]
    public async Task<TavernChatAuthorNote> ReadChat(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        await notes.ReadChatAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token);

    [HttpPut("/api/v1/ai/conversations/{id:guid}/author-note"), Consumes("application/json")]
    public async Task<TavernChatAuthorNote> SaveChat(Guid id, SaveTavernChatAuthorNote command, CancellationToken token) =>
        await notes.SaveChatAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpGet("/api/v1/tavern/characters/{id:guid}/author-note")]
    public async Task<TavernCharacterAuthorNoteSettings> ReadCharacter(Guid id, CancellationToken token) =>
        await notes.ReadCharacterAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPut("/api/v1/tavern/characters/{id:guid}/author-note"), Consumes("application/json")]
    public async Task<TavernCharacterAuthorNoteSettings> SaveCharacter(Guid id, SaveTavernCharacterAuthorNote command, CancellationToken token) =>
        await notes.SaveCharacterAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
}
