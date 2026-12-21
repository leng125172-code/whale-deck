using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Files;
using WhaleDeck.Api.Security;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Authorize(Policy = "Administrator")]
[Route("api/v1/backups/records")]
public sealed class ApplicationBackupDownloadsController(ApplicationBackupDownload downloads, TerminalCookieIdentity identity) : ControllerBase
{
    [HttpGet("{id:guid}/download"), Produces("application/octet-stream")]
    public async Task<IActionResult> Download(Guid id, [FromQuery] string expectedVersion)
    {
        if (Request.Headers.ContainsKey("Range") || HttpMethods.IsHead(Request.Method)) return BadRequest();
        if (Request.Headers.ContainsKey("Origin") && !SameOriginWriteProtection.IsSameOrigin(Request)) return Forbid();
        var site = Request.Headers["Sec-Fetch-Site"];
        if (site.Count != 0 ? site.ToString() != "same-origin" : !HasPanelReferrer()) return Forbid();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        lifetime.CancelAfter(TimeSpan.FromMinutes(30));
        var login = await identity.ReadAsync(HttpContext);
        async Task<TerminalActor> ReadLogin() => (await identity.ReadAsync(HttpContext, login.Key)).Actor;
        try
        {
            var frames = downloads.ReadAsync(login.Actor, id, expectedVersion, ReadLogin, lifetime.Token);
            await FileHttpTransport.CopyBackupVerifiedAsync(frames, Response, expectedVersion, lifetime.Token);
            return new EmptyResult();
        }
        catch
        {
            if (Response.HasStarted) HttpContext.Abort();
            else Response.Clear();
            throw;
        }
    }

    private bool HasPanelReferrer()
    {
        // Browsers omit Fetch Metadata on plain HTTP LAN addresses.
        if (Request.Headers.Referer.Count != 1 || !Uri.TryCreate(Request.Headers.Referer[0], UriKind.Absolute, out var origin) ||
            !string.IsNullOrEmpty(origin.UserInfo)) return false;
        var expected = new UriBuilder(Request.Scheme, Request.Host.Host, Request.Host.Port ?? -1).Uri;
        return Uri.Compare(origin, expected, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }
}
