using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/ai/conversations")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(128 * 1024)]
public sealed class TavernConversationsController(TavernConversations conversations, TerminalCookieIdentity identity,
    TavernContext context) : ControllerBase
{
    [HttpGet("{id:guid}/context")]
    public async Task<TavernContextInspection> InspectContext(Guid id, [FromQuery] long expectedVersion,
        [FromQuery] string? tokenizer = null, [FromQuery] int maximumTextTokens = 8192,
        [FromQuery] string generationMode = "normal", [FromQuery] Guid? personaId = null, [FromQuery] long? personaSettingsVersion = null,
        [FromQuery] string? timeZoneId = null, [FromQuery] string? locale = null, CancellationToken token = default) =>
        await context.InspectAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, tokenizer,
            maximumTextTokens, generationMode, token, personaSettingsVersion.HasValue
                ? new TavernPersonaSelection(personaId, personaSettingsVersion.Value) : personaId.HasValue
                    ? throw new ArgumentException("TAVERN_PERSONA_INVALID") : null, new(timeZoneId, locale));

    [HttpGet]
    public async Task<TavernConversationPage> List([FromQuery] Guid? characterId,
        [FromQuery] int offset = 0, [FromQuery] int take = 30, CancellationToken token = default) =>
        await conversations.ListAsync((await identity.ReadAsync(HttpContext)).Actor, characterId, offset, take, token);

    [HttpGet("{id:guid}")]
    public async Task<TavernConversationDetail> Get(Guid id, [FromQuery] long? before, [FromQuery] long? version,
        CancellationToken token) =>
        await conversations.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, id, before, version, token);

    [HttpPut("{id:guid}"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernConversation> Create(Guid id, CreateTavernConversation command, CancellationToken token) =>
        await conversations.CreateAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpGet("{id:guid}/transcript.txt")]
    public async Task<FileContentResult> ExportText(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        File(await conversations.ExportTextAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token),
            "text/plain; charset=utf-8", $"tavern-chat-{id:D}.txt");

    [HttpGet("{id:guid}/archive.jsonl")]
    public async Task<FileContentResult> ExportJsonl(Guid id, [FromQuery] long expectedVersion, CancellationToken token) =>
        File(await conversations.ExportJsonlAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token),
            "application/x-ndjson; charset=utf-8", $"tavern-chat-{id:D}.jsonl");

    [HttpPut("{id:guid}/archive.jsonl"), Consumes("application/x-ndjson", "application/jsonl", "application/json", "text/plain"),
     RequestSizeLimit(TavernChatJsonl.MaximumBytes)]
    public async Task<TavernConversation> ImportJsonl(Guid id, [FromQuery] Guid characterId, CancellationToken token,
        [FromQuery] string sourceFormat = "jsonl", [FromQuery] int? historyIndex = null) =>
        await conversations.ImportJsonlAsync((await identity.ReadAsync(HttpContext)).Actor, id, characterId, Request.Body,
            token, sourceFormat, historyIndex);

    [HttpPut("{parent:guid}/branches/{id:guid}"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernConversation> CreateBranch(Guid parent, Guid id, CreateTavernBranch command, CancellationToken token) =>
        await conversations.CreateBranchAsync((await identity.ReadAsync(HttpContext)).Actor, parent, id, command, token);

    [HttpPut("{id:guid}/title"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernConversation> Rename(Guid id, RenameTavernConversation command, CancellationToken token) =>
        await conversations.RenameAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] long expectedVersion, CancellationToken token)
    {
        await conversations.DeleteAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token);
        return NoContent();
    }

    [HttpPost("{id:guid}/messages"), Consumes("application/json")]
    public async Task<TavernConversation> Append(Guid id, AppendTavernMessage command, CancellationToken token) =>
        await conversations.AppendAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpPut("{id:guid}/persona-sync"), Consumes("application/json"), RequestSizeLimit(4096)]
    public async Task<TavernConversation> SyncPersona(Guid id, SyncTavernPersona command, CancellationToken token) =>
        await conversations.SyncPersonaAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);

    [HttpPut("{id:guid}/messages/{message:guid}"), Consumes("application/json")]
    public async Task<TavernConversation> Edit(Guid id, Guid message, EditTavernMessage command, CancellationToken token) =>
        await conversations.EditAsync((await identity.ReadAsync(HttpContext)).Actor, id, message, command, token);

    [HttpPut("{id:guid}/messages/{message:guid}/swipe"), Consumes("application/json"), RequestSizeLimit(1024)]
    public async Task<TavernConversation> SelectSwipe(Guid id, Guid message, SelectTavernSwipe command, CancellationToken token) =>
        await conversations.SelectSwipeAsync((await identity.ReadAsync(HttpContext)).Actor, id, message, command, token);

    [HttpPost("{id:guid}/messages/{message:guid}/copies"), Consumes("application/json"), RequestSizeLimit(1024)]
    public async Task<TavernConversation> Copy(Guid id, Guid message, CopyTavernMessage command, CancellationToken token) =>
        await conversations.CopyAsync((await identity.ReadAsync(HttpContext)).Actor, id, message, command, token);

    [HttpPost("{id:guid}/messages/{message:guid}/move"), Consumes("application/json"), RequestSizeLimit(1024)]
    public async Task<TavernConversation> Move(Guid id, Guid message, MoveTavernMessage command, CancellationToken token) =>
        await conversations.MoveAsync((await identity.ReadAsync(HttpContext)).Actor, id, message, command, token);

    [HttpPost("{id:guid}/messages/remove"), Consumes("application/json"), RequestSizeLimit(8192)]
    public async Task<TavernConversation> Remove(Guid id, RemoveTavernMessages command, CancellationToken token) =>
        await conversations.RemoveAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
}
