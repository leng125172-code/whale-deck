using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Api.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize(Policy = "Administrator"), Route("api/v1/websites/certificates")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(2 * 1024 * 1024)]
[WebsiteJsonInput(LimitBytes = 2 * 1024 * 1024,
    AllowedProperties = new[] { "displayName", "expectedVersion", "certificateChainPem", "privateKeyPem", "names", "algorithm", "days", "confirmed" })]
public sealed class WebsiteCertificatesController(WebsiteCertificateManagement certificates, TerminalCookieIdentity identity,
    WebsiteCertificateInspection inspection) : ControllerBase
{
    [HttpGet]
    public async Task<WebsiteCertificatePage> List([FromQuery] Guid? after = null, [FromQuery] int take = 30, CancellationToken token = default) =>
        await certificates.ListAsync((await identity.ReadAsync(HttpContext)).Actor, after, take, token);

    [HttpGet("expiry")]
    public async Task<WebsiteExpiryReport> Expiry([FromServices] WebsiteCertificateExpiry expiry, CancellationToken token) =>
        await expiry.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpGet("{id:guid}")]
    public async Task<WebsiteCertificateEntry> Get(Guid id, CancellationToken token) =>
        await certificates.GetAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpGet("{id:guid}/inspection")]
    public async Task<ActionResult<WebsiteCertificateInspectionResult>> Inspect(Guid id, [FromQuery] long expectedVersion, CancellationToken token)
    {
        if (Request.Query.Count != 1 || Request.Query["expectedVersion"].Count != 1) return BadRequest();
        return Ok(await inspection.CheckAsync((await identity.ReadAsync(HttpContext)).Actor, id, expectedVersion, token));
    }

    [HttpPost("{id:guid}/inspection/online"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteOnlineInspectionResult>> InspectOnline(Guid id,
        WebsiteCertificateOnlineBody body, [FromServices] WebsiteCrlPathCheck online,
        [FromServices] IWebsiteCertificateRevocationStore revocations, CancellationToken token)
    {
        if (!body.Confirmed || Request.Query.Count != 0) return BadRequest();
        return Ok(await inspection.CheckOnlineAsync((await identity.ReadAsync(HttpContext)).Actor, id, body.ExpectedVersion, online, revocations, token));
    }

    [HttpGet("changes/{key:guid}")]
    public async Task<WebsiteCertificateResult> Receipt(Guid key, CancellationToken token) =>
        await certificates.ReceiptAsync((await identity.ReadAsync(HttpContext)).Actor, key, token);

    [HttpPut("{id:guid}/import"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteCertificateResult>> Import(Guid id, WebsiteCertificateImportBody body, CancellationToken token)
    {
        if (!TryKey(out var key)) return BadRequest();
        return Ok(await certificates.ImportAsync((await identity.ReadAsync(HttpContext)).Actor, key, id, body.ExpectedVersion,
            body.DisplayName, body.CertificateChainPem, body.PrivateKeyPem, token));
    }

    [HttpPut("{id:guid}/self-signed"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteCertificateResult>> SelfSigned(Guid id, WebsiteCertificateSelfSignedBody body, CancellationToken token)
    {
        if (!TryKey(out var key) || !Enum.TryParse<WebsiteCertificateKeyAlgorithm>(body.Algorithm, out var algorithm) ||
            algorithm.ToString() != body.Algorithm || !Enum.IsDefined(algorithm)) return BadRequest();
        return Ok(await certificates.SelfSignedAsync((await identity.ReadAsync(HttpContext)).Actor, key, id, body.ExpectedVersion,
            body.DisplayName, body.Names, algorithm, body.Days, token));
    }

    [HttpPost("{id:guid}/delete"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteCertificateResult>> Delete(Guid id, WebsiteCertificateDeleteBody body, CancellationToken token)
    {
        if (!TryKey(out var key)) return BadRequest();
        return Ok(await certificates.DeleteAsync((await identity.ReadAsync(HttpContext)).Actor, key, id,
            body.ExpectedVersion, body.Confirmed, token));
    }

    private bool TryKey(out Guid key)
    {
        key = Guid.Empty; var value = Request.Headers["Idempotency-Key"];
        return value.Count == 1 && Guid.TryParseExact(value[0], "D", out key) && key != Guid.Empty && key.ToString("D") == value[0];
    }
}
