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

    [HttpGet("characters/{id:guid}/conversion")]
    public async Task<TavernPersonaConversionPreview> Conversion(Guid id, CancellationToken token) =>
        await personas.ReadConversionAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPost("characters/{id:guid}/conversion"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernPersonaSettings> Convert(Guid id, ConvertTavernCharacterPersona command, CancellationToken token) =>
        await personas.ConvertAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpGet("backup")]
    public async Task<FileContentResult> Backup(CancellationToken token) =>
        File(await personas.ExportAsync((await identity.ReadAsync(HttpContext)).Actor, token),
            "application/json; charset=utf-8", "whaledeck-personas.json");

    [HttpPost("restore"), Consumes("application/json"), RequestSizeLimit(TavernPersonas.MaximumBackupBytes + 16 * 1024)]
    public async Task<TavernPersonaRestoreResult> Restore(RestoreTavernPersonas command, CancellationToken token) =>
        await personas.RestoreAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);

    [HttpPost("conversations/{id:guid}/enter"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernPersonaEntry> Enter(Guid id, EnterTavernPersona command, CancellationToken token) =>
        await personas.EnterAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpPut("conversations/{id:guid}/binding"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernPersonaEntry> BindChat(Guid id, BindTavernChatPersona command, CancellationToken token) =>
        await personas.BindChatAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpGet("{id:guid}/avatar.png")]
    public async Task<IActionResult> ReadAvatar(Guid id, [FromQuery] bool still, CancellationToken token)
    {
        var image = await personas.ReadAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, still, token);
        return image is null ? NoContent() : File(image, "image/png");
    }

    [HttpPut("{id:guid}/avatar.png"), Consumes("image/png", "image/apng"), RequestSizeLimit(TavernPngCard.MaximumImageBytes)]
    public async Task<TavernPersonaSettings> UploadAvatar(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        await personas.SaveAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, Request.Body, token);

    [HttpDelete("{id:guid}/avatar.png")]
    public async Task<TavernPersonaSettings> RemoveAvatar(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        await personas.SaveAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, null, token);
}
