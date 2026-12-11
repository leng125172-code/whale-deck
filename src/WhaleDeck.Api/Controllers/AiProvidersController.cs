using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize, Route("api/v1/ai/providers")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(AiProviderRules.MaximumBytes)]
public sealed class AiProvidersController(AiProviderRegistryService registry, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<AiProviderRegistry> Read(CancellationToken token) =>
        await registry.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);
    [HttpPut, Consumes("application/json")]
    public async Task<AiProviderRegistry> Save(SaveAiProviderRegistry command, CancellationToken token) =>
        await registry.SaveAsync((await identity.ReadAsync(HttpContext)).Actor, command, token);
    [HttpPut("connections/{id:guid}/credential"), Consumes("application/json"), RequestSizeLimit(AiProviderRules.MaximumCredentialBytes)]
    public async Task<AiProviderRegistry> Credential(Guid id, ChangeAiCredential command, CancellationToken token) =>
        await registry.ChangeCredentialAsync((await identity.ReadAsync(HttpContext)).Actor, id, command, token);
}
