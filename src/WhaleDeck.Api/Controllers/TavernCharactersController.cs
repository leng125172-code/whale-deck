using System.Text.Json;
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
    public async Task<TavernCharacterAccess> Access(CancellationToken token) =>
        await characters.AccessAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpGet]
    public async Task<TavernCharacterPage> List([FromQuery] TavernCharacterListQuery query, CancellationToken token) =>
        await characters.ListAsync((await identity.ReadAsync(HttpContext)).Actor, query, token);

    [HttpPost("search"), Consumes("application/json"), RequestSizeLimit(65536)]
    public async Task<TavernCharacterPage> Search(TavernCharacterListQuery query, CancellationToken token) =>
        await characters.ListAsync((await identity.ReadAsync(HttpContext)).Actor, query, token);

    [HttpGet("tags")]
    public async Task<string[]> ListTags([FromQuery] string? search, CancellationToken token) =>
        await characters.ListTagsAsync((await identity.ReadAsync(HttpContext)).Actor, search, token);

    [HttpPost("organization"), Consumes("application/json"), RequestSizeLimit(65536)]
    public async Task<TavernCharacterSummary[]> Organize(OrganizeTavernCharacters command, CancellationToken token) =>
        await characters.OrganizeAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);

    [HttpPost("tags/change"), Consumes("application/json"), RequestSizeLimit(2048)]
    public async Task<TavernLibraryTagResult> ChangeTag(ChangeTavernLibraryTag command, CancellationToken token) =>
        await characters.ChangeTagAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);

    [HttpGet("library/layout")]
    public async Task<TavernLibraryLayout> ReadLayout(CancellationToken token) =>
        await characters.ReadLayoutAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpPut("library/layout"), Consumes("application/json"), RequestSizeLimit(512 * 1024)]
    public async Task<TavernLibraryLayout> SaveLayout(TavernLibraryLayout layout, CancellationToken token) =>
        await characters.SaveLayoutAsync((await identity.ReadAsync(HttpContext)).Actor, layout, token);

    [HttpGet("library/backup")]
    public async Task<FileContentResult> ExportLibrary(CancellationToken token) =>
        File(await characters.ExportLibraryAsync((await identity.ReadAsync(HttpContext)).Actor, token),
            "application/json; charset=utf-8", "whaledeck-character-library.json");

    [HttpPost("library/restore"), Consumes("application/json"),
     RequestSizeLimit(TavernCharacters.MaximumLibraryBackupBytes + 64 * 1024)]
    public async Task<TavernLibraryRestoreResult> RestoreLibrary(RestoreTavernLibrary command, CancellationToken token) =>
        await characters.RestoreLibraryAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);

    [HttpGet("{id:guid}")]
    public async Task<TavernCharacter> Get(Guid id, CancellationToken token) =>
        await characters.GetAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpGet("{id:guid}/token-statistics")]
    public async Task<TavernCharacterTokenStatistics> TokenStatistics(Guid id, [FromQuery] string? tokenizer, CancellationToken token) =>
        await characters.TokenStatisticsAsync((await identity.ReadAsync(HttpContext)).Actor, id, tokenizer, token);

    [HttpGet("{id:guid}/chat-statistics")]
    public async Task<TavernCharacterChatStatistics> ChatStatistics(Guid id, CancellationToken token) =>
        await characters.ChatStatisticsAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPut("{id:guid}/organization"), Consumes("application/json"), RequestSizeLimit(65536)]
    public async Task<TavernCharacter> SaveOrganization(Guid id, SaveTavernCharacterOrganization command,
        CancellationToken token) => await characters.SaveOrganizationAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpGet("{id:guid}/avatar.png")]
    public async Task<IActionResult> ReadAvatar(Guid id, [FromQuery] bool still, CancellationToken token)
    {
        var image = await characters.GetAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, still, token);
        return image is null ? NoContent() : File(image, "image/png");
    }

    [HttpPut("{id:guid}/avatar.png"), Consumes("image/png", "image/apng"), RequestSizeLimit(TavernPngCard.MaximumImageBytes)]
    public async Task<TavernCharacter> UploadAvatar(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        await characters.SaveAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, Request.Body, token);

    [HttpDelete("{id:guid}/avatar.png")]
    public async Task<TavernCharacter> RemoveAvatar(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        await characters.SaveAvatarAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, null, token);

    [HttpPut("{id:guid}/card"), Consumes("application/json"), RequestSizeLimit(TavernCharacterCard.MaximumBytes)]
    public async Task<ActionResult<TavernCharacter>> Import(
        Guid id, [FromQuery] long expectedVersion, [FromQuery] bool preview, [FromBody] JsonElement card, CancellationToken token)
    {
        var result = await characters.ImportAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, card, preview, token);
        return ImportResponse(id, result);
    }

    [HttpGet("{id:guid}/card")]
    public async Task<FileContentResult> Export(Guid id, [FromQuery] long? expectedVersion, CancellationToken token) =>
        File(await characters.ExportAsync((await identity.ReadAsync(HttpContext)).Actor, id, token, expectedVersion),
            "application/json; charset=utf-8", $"tavern-character-{id:D}.json");

    [HttpPut("{id:guid}/card-link"), Consumes("application/json"), RequestSizeLimit(8192)]
    public async Task<ActionResult<TavernCharacter>> ImportLink(Guid id, [FromQuery] long expectedVersion,
        [FromQuery] bool preview, ImportTavernCharacterLink command, [FromServices] ITavernCardLinkSource source, CancellationToken token)
    {
        var result = await characters.ImportLinkAsync((await identity.ReadAsync(HttpContext)).Actor, id,
            expectedVersion, command, source, preview, token);
        return ImportResponse(id, result);
    }

    [HttpPut("{id:guid}/card.png"), Consumes("image/png", "image/apng"), RequestSizeLimit(TavernPngCard.MaximumBytes)]
    public async Task<ActionResult<TavernCharacter>> ImportPng(Guid id, [FromQuery] long expectedVersion,
        [FromQuery] bool preview, CancellationToken token)
    {
        var result = await characters.ImportPngAsync((await identity.ReadAsync(HttpContext)).Actor, id,
            expectedVersion, Request.Body, preview, token);
        return ImportResponse(id, result);
    }

    [HttpGet("{id:guid}/card.png")]
    public async Task<FileContentResult> ExportPng(Guid id, [FromQuery] long? expectedVersion, CancellationToken token) =>
        File(await characters.ExportPngAsync((await identity.ReadAsync(HttpContext)).Actor, id, token, expectedVersion),
            "image/png", $"tavern-character-{id:D}.png");

    [HttpPut("{id:guid}/card.charx"), Consumes("application/zip", "application/x-zip-compressed", "application/octet-stream"),
     RequestSizeLimit(TavernCharxCard.MaximumBytes)]
    public async Task<ActionResult<TavernCharacter>> ImportCharx(Guid id, [FromQuery] long expectedVersion,
        [FromQuery] bool preview, CancellationToken token)
    {
        var result = await characters.ImportCharxAsync((await identity.ReadAsync(HttpContext)).Actor, id,
            expectedVersion, Request.Body, preview, token);
        return ImportResponse(id, result);
    }

    [HttpPut("{id:guid}/card-preview/{previewId:guid}"), Consumes("application/json"), RequestSizeLimit(65536)]
    public async Task<ActionResult<TavernCharacter>> ConfirmImport(Guid id, Guid previewId, ConfirmTavernCardImport command,
        CancellationToken token)
    {
        var saved = await characters.ConfirmImportAsync((await identity.ReadAsync(HttpContext)).Actor, id, previewId, command, token);
        return saved.Version == 1 ? CreatedAtAction(nameof(Get), new { id }, saved) : Ok(saved);
    }

    [HttpDelete("{id:guid}/card-preview/{previewId:guid}")]
    public async Task<IActionResult> DiscardImport(Guid id, Guid previewId, CancellationToken token)
    {
        await characters.DiscardImportAsync((await identity.ReadAsync(HttpContext)).Actor, id, previewId, token);
        return NoContent();
    }

    private ActionResult<TavernCharacter> ImportResponse(Guid id, TavernCardImportResult result) =>
        result.Preview is not null ? Accepted(result.Preview) :
        result.Character?.Version == 1 ? CreatedAtAction(nameof(Get), new { id }, result.Character) : Ok(result.Character);

    [HttpGet("{id:guid}/card.charx")]
    public async Task<FileContentResult> ExportCharx(Guid id, [FromQuery] long? expectedVersion, CancellationToken token) =>
        File(await characters.ExportCharxAsync((await identity.ReadAsync(HttpContext)).Actor, id, token, expectedVersion),
            "application/zip", $"tavern-character-{id:D}.charx");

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
