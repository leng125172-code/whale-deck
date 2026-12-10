using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/tavern/regex")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(3 * TavernRegex.MaximumTextBytes)]
public sealed class TavernRegexController(TavernRegexSettingsService settings, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet("{target:guid}")]
    public async Task<TavernRegexSettings> Read(Guid target, CancellationToken token) =>
        await settings.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, target, token);

    [HttpPut("{target:guid}"), Consumes("application/json")]
    public async Task<TavernRegexSettings> Save(Guid target, SaveTavernRegexSettings command, CancellationToken token) =>
        await settings.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, target, command, token);

    [HttpPost("{source:guid}/move"), Consumes("application/json")]
    public async Task<TavernRegexMoveResult> Move(Guid source, MoveTavernRegexScript command, CancellationToken token) =>
        await settings.MoveAsync((await identity.ReadAsync(HttpContext)).Actor, source, command, token);

    [HttpPut("{target:guid}/import"), Consumes("application/json"), RequestSizeLimit(TavernRegex.MaximumTextBytes)]
    public async Task<TavernRegexSettings> Import(Guid target, [FromQuery] long expectedVersion, CancellationToken token) =>
        await settings.ImportAsync((await identity.ReadAsync(HttpContext)).Actor, target, expectedVersion, Request.Body, token);

    [HttpGet("{target:guid}/export")]
    public async Task<FileContentResult> Export(Guid target, [FromQuery] long expectedVersion, CancellationToken token) =>
        File(await settings.ExportAsync((await identity.ReadAsync(HttpContext)).Actor, target, expectedVersion, token),
            "application/json; charset=utf-8", "whaledeck-regex.json");

    [HttpPost("test"), Consumes("application/json")]
    public async Task<TavernRegexInspection> Inspect(TestTavernRegex command, CancellationToken token) =>
        await settings.InspectAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
}
