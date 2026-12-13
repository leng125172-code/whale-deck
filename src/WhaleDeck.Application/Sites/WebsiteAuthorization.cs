using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Application.Sites;

/// <summary>Current privileged identity and real BFF session checks; never trusts cached navigation groups.</summary>
public sealed class WebsiteAuthorization(IPrivilegedIdentityDirectory identity, ILoginSessionRegistry sessions, TimeProvider clock)
{
    public async Task RequireAdministratorAsync(TerminalActor actor, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!BffSessionValidation.ValidBinding(actor.LoginBinding)) throw Denied();
        FileManagementService.ValidateActor(actor);
        await RequireLoginAsync(actor, token);
        var current = await identity.ResolveForPrivilegedActionAsync(actor.Subject, actor.Name, token);
        if (current.Subject != actor.Subject || !current.IsAdministrator || current.PermissionExpiresAtUtc <= clock.GetUtcNow())
            throw Denied();
        await RequireLoginAsync(actor, token);
    }

    private async Task RequireLoginAsync(TerminalActor actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token)) throw Denied();
        token.ThrowIfCancellationRequested();
    }
    private static UnauthorizedAccessException Denied() => new("WEBSITE_CURRENT_ADMINISTRATOR_AND_LOGIN_REQUIRED");
}
