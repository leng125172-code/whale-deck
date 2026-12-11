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

    [HttpPost("presets/{kind}/{id:guid}/import"), RequestSizeLimit(TavernTemplatePresetJson.MaximumBytes)]
    public async Task<TavernTemplateSettings> Import(string kind, Guid id, [FromQuery] long expectedVersion,
        [FromQuery] bool replace, CancellationToken token) =>
        await settings.ImportAsync((await identity.ReadAsync(HttpContext)).Actor, kind, id, expectedVersion, replace, Request.Body, token);

    [HttpGet("presets/{kind}/{id:guid}/export")]
    public async Task<FileContentResult> Export(string kind, Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        File(await settings.ExportAsync((await identity.ReadAsync(HttpContext)).Actor, kind, id, expectedVersion, token),
            "application/json; charset=utf-8", "tavern-template.json");
}
