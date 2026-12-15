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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteAcmeSubmitBody([property: JsonRequired] Guid SiteId, [property: JsonRequired] long PublishedVersion,
    [property: JsonRequired] Guid CertificateId, [property: JsonRequired] long ExpectedVersion,
    [property: JsonRequired] string[] Domains, [property: JsonRequired] string? AcceptedTerms,
    [property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteAcmeConfirmBody([property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteAcmeCloseBody([property: JsonRequired] Guid CertificateId,
    [property: JsonRequired] string ExpectedState, [property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteRenewalBody([property: JsonRequired] Guid CertificateId,
    [property: JsonRequired] long CertificateVersion, [property: JsonRequired] long Revision,
    [property: JsonRequired] bool Enabled, [property: JsonRequired] bool Confirmed);

[ApiController, Authorize(Policy = "Administrator"), Route("api/v1/websites/certificates/acme")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(8192)]
[WebsiteRpcErrors, WebsiteJsonInput(LimitBytes = 8192)]
public sealed class WebsiteAcmeController(WebsiteAcmeManagement orders, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpPost("directory"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeDirectory>> Directory(WebsiteAcmeConfirmBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!body.Confirmed || Request.Query.Count != 0) return BadRequest();
        return Ok(await issuance.DirectoryAsync((await identity.ReadAsync(HttpContext)).Actor, token));
    }

    [HttpPost("{id:guid}/submit"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeOrderView>> Submit(Guid id, WebsiteAcmeSubmitBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        var request = new WebsiteAcmeRequest(id, body.SiteId, body.PublishedVersion, body.CertificateId,
            body.ExpectedVersion, body.Domains, body.AcceptedTerms);
        return Ok(await issuance.SubmitAsync((await identity.ReadAsync(HttpContext)).Actor, request, body.Confirmed, token));
    }

    [HttpPost("{id:guid}/review"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeOrderView>> Review(Guid id, WebsiteAcmeConfirmBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        return Ok(await issuance.ReviewAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.Confirmed, token));
    }

    [HttpPost("{id:guid}/close"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeOrderView>> Close(Guid id, WebsiteAcmeCloseBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        return Ok(await issuance.CloseAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.CertificateId,
            body.ExpectedState, body.Confirmed, token));
    }

    [HttpPost("{id:guid}/verify"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeOrderView>> Verify(Guid id, WebsiteAcmeConfirmBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        var result = await issuance.EnqueueAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.Confirmed, token);
        return result.State is "Queued" or "Verifying" ? Accepted(result) : Ok(result);
    }

    [HttpPost("{id:guid}/complete"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAcmeOrderView>> Complete(Guid id, WebsiteAcmeConfirmBody body,
        [FromServices] WebsiteAcmeIssuance issuance, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        return Ok(await issuance.CompleteAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.Confirmed, token));
    }

    [HttpPost("{id:guid}/renewal"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteRenewalView>> Renewal(Guid id, WebsiteRenewalBody body,
        [FromServices] WebsiteAcmeRenewals renewals, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        var change = new WebsiteRenewalChange(id, body.CertificateId, body.CertificateVersion, body.Revision, body.Enabled);
        return Ok(await renewals.ChangeAsync((await identity.ReadAsync(HttpContext)).Actor, change, body.Confirmed, token));
    }

    private bool Matches(Guid id)
    {
        var key = Request.Headers["Idempotency-Key"];
        return id != Guid.Empty && Request.Query.Count == 0 && key.Count == 1 && key[0] == id.ToString("D");
    }

    [HttpGet]
    public async Task<ActionResult<WebsiteAcmePage>> List([FromQuery] Guid? after, CancellationToken token)
    {
        if (Request.Query.Count != (after.HasValue ? 1 : 0) || Request.Query["after"].Count > 1) return BadRequest();
        return Ok(await orders.ListAsync((await identity.ReadAsync(HttpContext)).Actor, after, token));
    }

    [HttpPost("{id:guid}/store"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteCertificateResult>> Store(Guid id, WebsiteAcmeStoreBody body, CancellationToken token)
    {
        if (!Matches(id)) return BadRequest();
        return Ok(await orders.StoreAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.CertificateId,
            body.ExpectedVersion, body.DisplayName, body.Confirmed, token));
    }
}
