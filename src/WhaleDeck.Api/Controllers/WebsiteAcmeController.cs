using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Api.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteAcmeStoreBody([property: JsonRequired] Guid CertificateId,
    [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string DisplayName,
    [property: JsonRequired] bool Confirmed);

[ApiController, Authorize(Policy = "Administrator"), Route("api/v1/websites/certificates/acme")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(4096)]
[WebsiteRpcErrors, WebsiteJsonInput(LimitBytes = 4096)]
public sealed class WebsiteAcmeController(WebsiteAcmeManagement orders, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<WebsiteAcmePage>> List([FromQuery] Guid? after, CancellationToken token)
    {
        if (Request.Query.Count != (after.HasValue ? 1 : 0) || Request.Query["after"].Count > 1) return BadRequest();
        return Ok(await orders.ListAsync((await identity.ReadAsync(HttpContext)).Actor, after, token));
    }

    [HttpPost("{id:guid}/store"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteCertificateResult>> Store(Guid id, WebsiteAcmeStoreBody body, CancellationToken token)
    {
        var key = Request.Headers["Idempotency-Key"];
        if (Request.Query.Count != 0 || key.Count != 1 || key[0] != id.ToString("D")) return BadRequest();
        return Ok(await orders.StoreAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.CertificateId,
            body.ExpectedVersion, body.DisplayName, body.Confirmed, token));
    }
}
