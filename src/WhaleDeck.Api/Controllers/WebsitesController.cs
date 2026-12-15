using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Api.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Controllers;

[ApiController, Authorize(Policy = "Administrator"), Route("api/v1/websites")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(WebsiteJsonInputAttribute.MaximumBytes)]
[WebsiteJsonInput, WebsiteRpcErrors]
public sealed class WebsitesController(WebsiteManagement websites, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpPost("{id:guid}/homepage-checks"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteHomepageReport>> CheckHomepage(Guid id, WebsiteHomepageBody command,
        [FromServices] WebsiteHomepage homepage, CancellationToken token)
    {
        if (Request.Query.Count != 0) return BadRequest();
        return Ok(await homepage.CheckAsync((await identity.ReadAsync(HttpContext)).Actor, id, command.PublishedVersion,
            command.ListenerIndex, command.HostnameIndex, token));
    }

    [HttpGet("{id:guid}/availability")]
    public async Task<ActionResult<WebsiteAvailabilityView>> Availability(Guid id,
        [FromServices] WebsiteAvailability monitor, CancellationToken token)
    {
        if (Request.Query.Count != 0) return BadRequest();
        return Ok(await monitor.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, id, token));
    }

    [HttpPut("{id:guid}/availability"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteAvailabilityView>> UpdateAvailability(Guid id, WebsiteAvailabilityBody command,
        [FromServices] WebsiteAvailability monitor, CancellationToken token)
    {
        if (Request.Query.Count != 0) return BadRequest();
        return Ok(await monitor.ChangeAsync((await identity.ReadAsync(HttpContext)).Actor, id,
            new(command.PublishedVersion, command.Revision, command.ListenerIndex, command.HostnameIndex, command.Enabled), token));
    }

    [HttpGet("{id:guid}/traffic")]
    public async Task<ActionResult<WebsiteTrafficReport>> Traffic(Guid id, [FromServices] WebsiteTraffic traffic,
        [FromQuery] int hours = 24, [FromQuery] int? statusClass = null, [FromQuery] int? status = null,
        [FromQuery] int minDurationMs = 0, [FromQuery] long minBodyBytes = 0, [FromQuery] string order = "recent",
        CancellationToken token = default)
    {
        if (Request.Query.Any(pair => pair.Key is not ("hours" or "statusClass" or "status" or "minDurationMs" or
            "minBodyBytes" or "order") || pair.Value.Count != 1 ||
            string.IsNullOrWhiteSpace(pair.Value[0]))) return BadRequest();
        return Ok(await traffic.ReadAsync((await identity.ReadAsync(HttpContext)).Actor, id,
            new(hours, statusClass, status, minDurationMs, minBodyBytes, order), token));
    }

    [HttpGet("runtime")]
    public async Task<WebsiteRuntimeView> Runtime(CancellationToken token) =>
        await websites.RuntimeAsync((await identity.ReadAsync(HttpContext)).Actor, token);

    [HttpGet]
    public async Task<WebsiteDraftPage> List([FromQuery] Guid? after = null, [FromQuery] int take = 30, CancellationToken token = default) =>
        await websites.ListAsync((await identity.ReadAsync(HttpContext)).Actor, after, take, token);

    [HttpGet("{siteId:guid}")]
    public async Task<WebsitePublicationStatus> Get(Guid siteId, CancellationToken token) =>
        await websites.GetAsync((await identity.ReadAsync(HttpContext)).Actor, siteId, token);

    [HttpGet("{siteId:guid}/draft/receipt")]
    public async Task<ActionResult<WebsiteDraftSaveReceipt>> SaveReceipt(Guid siteId, CancellationToken token)
    {
        if (siteId == Guid.Empty || !TryKey(out var key) || Request.Query.Count != 0) return BadRequest();
        return Ok(await websites.FindSaveAsync((await identity.ReadAsync(HttpContext)).Actor, siteId, key, token));
    }

    [HttpPut("{siteId:guid}/draft"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteDraftWriteResult>> SaveDraft(Guid siteId, WebsiteDraftBody command, CancellationToken token)
    {
        if (!TryKey(out var key)) return BadRequest();
        if (command.Listeners.Any(listener => listener is null) || command.Tls?.Listeners.Any(listener => listener is null) == true) return BadRequest();
        var change = new WebsiteDraftChange(command.DisplayName, command.Listeners.Select(listener => new SiteListener(listener.Address, listener.Port)).ToArray(),
            command.Hostnames, command.IsDefault, command.ExpectedVersion, command.Tls is null ? null :
                new(command.Tls.CertificateId, command.Tls.CertificateVersion, command.Tls.Listeners.Select(listener => new SiteListener(listener.Address, listener.Port)).ToArray()), command.AllowHttp01,
            command.TransferLimits is { } limits ? new(limits.MaxConcurrentRequests, limits.DownloadKiBPerSecond) : null,
            command.HttpsRedirect is { } redirect ? new(redirect.Hostname, redirect.Port, redirect.StatusCode) : null);
        return Ok(await websites.WriteAsync((await identity.ReadAsync(HttpContext)).Actor, key, siteId, "Save", change, token));
    }

    [HttpPost("{siteId:guid}/draft/delete"), Consumes("application/json")]
    public async Task<ActionResult<WebsiteDraftWriteResult>> DeleteDraft(Guid siteId, WebsiteVersionBody command, CancellationToken token)
    {
        if (!TryKey(out var key)) return BadRequest();
        return Ok(await websites.DeleteDraftAsync((await identity.ReadAsync(HttpContext)).Actor, key, siteId, command.ExpectedVersion, token));
    }

    [HttpPost("{siteId:guid}/publication-plans"), Consumes("application/json")]
    public async Task<ActionResult<WebsitePublicationPlanView>> Prepare(Guid siteId, WebsitePlanBody command, CancellationToken token)
    {
        if (!TryKey(out var key)) return BadRequest();
        return Ok(await websites.PrepareAsync((await identity.ReadAsync(HttpContext)).Actor, key, siteId,
            command.DraftVersion, command.PublishedVersion, command.HostVersion, command.Action, token));
    }

    [HttpPost("publication-plans/{id:guid}/confirm"), Consumes("application/json")]
    public async Task<ActionResult<WebsitePublicationView>> Confirm(Guid id, WebsiteConfirmBody command, CancellationToken token)
    {
        if (!TryKey(out var key) || key != id) return BadRequest();
        var result = await websites.ConfirmAsync((await identity.ReadAsync(HttpContext)).Actor, id, command.Confirmation, command.Confirmed, token);
        return AcceptedAtAction(nameof(Publication), new { id = result.Id }, result);
    }

    [HttpPost("publication-plans/{id:guid}/resolve"), Consumes("application/json")]
    public async Task<ActionResult<WebsitePublicationRegistrationView>> Resolve(Guid id, WebsiteResolveBody command, CancellationToken token)
    {
        if (!TryKey(out var key) || key != id) return BadRequest();
        return Ok(await websites.ResolveAsync((await identity.ReadAsync(HttpContext)).Actor, id, command.Confirmation, token));
    }

    [HttpGet("publications/{id:guid}")]
    public async Task<WebsitePublicationView> Publication(Guid id, CancellationToken token) =>
        await websites.PublicationAsync((await identity.ReadAsync(HttpContext)).Actor, id, token);

    [HttpPost("publications/{id:guid}/cancel"), Consumes("application/json")]
    public async Task<ActionResult<WebsitePublicationView>> Cancel(Guid id, WebsiteVersionBody command, CancellationToken token)
    {
        if (!TryKey(out var key) || key != id) return BadRequest();
        return AcceptedAtAction(nameof(Publication), new { id },
            await websites.CancelAsync((await identity.ReadAsync(HttpContext)).Actor, id, command.ExpectedVersion, token));
    }

    private bool TryKey(out Guid key)
    {
        key = Guid.Empty;
        var header = Request.Headers["Idempotency-Key"];
        return header.Count == 1 && Guid.TryParseExact(header[0], "D", out key) && key != Guid.Empty && key.ToString("D") == header[0];
    }
}
