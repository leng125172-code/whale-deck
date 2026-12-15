using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Sites;

public sealed record WebsitePublicationPlanClaims(Guid Id, string ActorSubject, string LoginBinding,
    string PlanSha256, DateTimeOffset ExpiresAtUtc);
public sealed record WebsitePublicationPlanView(Guid Id, Guid SiteId, string Action, long DraftVersion,
    long PublishedVersion, long HostVersion, string State, DateTimeOffset ExpiresAtUtc, string Confirmation, string Notice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteDraftTlsSnapshot? Tls = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteTransferLimits? TransferLimits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteHttpsRedirect? HttpsRedirect = null);
public sealed record WebsitePublicationRegistrationView(string State, WebsitePublicationView? Publication);

public interface IWebsitePublicationPlanProtector
{
    string Sign(WebsitePublicationPlanClaims claims);
    WebsitePublicationPlanClaims Verify(string confirmation);
}

/// <summary>All operations share the publication/catalog transaction gate, including negative resolution.</summary>
public interface IWebsitePublicationPlanningRepository
{
    Task<WebsitePublicationPlan> PrepareAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationView> ConfirmAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        WebsiteRuntimeBinding runtime, IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationRegistrationView> ResolveAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        Func<CancellationToken, Task> authorize, CancellationToken token);
}

/// <summary>Installed server configuration, never populated from an HTTP request.</summary>
public sealed class WebsitePublicationPolicy(WebsiteRuntimeBinding runtime, IReadOnlyList<SiteListener> protectedListeners, bool supportsTls = false, bool supportsTraffic = false, bool supportsHomepageCheck = false, bool supportsTransferLimits = false, bool supportsHttpsRedirect = false)
{
    public bool SupportsTls { get; } = supportsTls;
    public bool SupportsHomepageCheck { get; } = supportsHomepageCheck;
    public bool SupportsHttpsRedirect { get; } = supportsHttpsRedirect && supportsTls;
    public bool SupportsTransferLimits { get; } = supportsTransferLimits;
    public bool SupportsTraffic { get; } = supportsTraffic;
    public WebsiteRuntimeBinding Runtime { get; } = runtime ?? throw new ArgumentNullException(nameof(runtime));
    public IReadOnlyList<SiteListener> ProtectedListeners { get; } = CopyProtected(runtime, protectedListeners);
    private static System.Collections.ObjectModel.ReadOnlyCollection<SiteListener> CopyProtected(WebsiteRuntimeBinding runtime, IReadOnlyList<SiteListener> listeners)
    {
        _ = StaticSiteConfiguration.Create([], listeners);
        var frozen = listeners.Select(StaticSiteConfiguration.NormalizeListener).ToArray();
        if (runtime.Allocation.Any(listener => frozen.Any(protectedListener => StaticSiteConfiguration.Overlaps(listener, protectedListener))))
            throw new ArgumentException("WEBSITE_PUBLICATION_PROTECTED_ALLOCATION");
        return Array.AsReadOnly(frozen);
    }
}

/// <summary>Administrator/BFF authorization and explicit confirmation; not registered until resource/RPC integration.</summary>
public sealed class WebsitePublicationPlanning(WebsiteAuthorization authorization, IWebsitePublicationPlanningRepository repository,
    IWebsitePublicationPlanProtector protector, WebsitePublicationPolicy policy)
{
    public async Task<WebsitePublicationPlanView> PrepareAsync(TerminalActor actor, Guid key, Guid siteId, long draftVersion,
        long publishedVersion, long hostVersion, string action, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var command = WebsitePublicationCommand.Create(actor, key, siteId, draftVersion, publishedVersion, hostVersion, action, policy.Runtime);
        var row = await repository.PrepareAsync(command, policy.ProtectedListeners, ct => authorization.RequireAdministratorAsync(actor, ct), token);
        var approval = WebsitePublicationApproval.Read(row);
        if (approval.HttpsRedirect is not null && !policy.SupportsHttpsRedirect)
            throw new InvalidOperationException("WEBSITE_HTTPS_REDIRECT_UNAVAILABLE");
        if (approval.TransferLimits is not null && !policy.SupportsTransferLimits)
            throw new InvalidOperationException("WEBSITE_TRANSFER_LIMITS_UNAVAILABLE");
        var signature = protector.Sign(new(row.Id, row.ActorSubject, row.LoginBinding, row.PlanSha256, row.ExpiresAtUtc));
        return new(row.Id, row.SiteId, action, draftVersion, publishedVersion, hostVersion, row.State, row.ExpiresAtUtc, signature,
            action == "Publish" ? "将批准的草稿发布到本机监听地址，替换当前网站配置；其他已发布站点保留。结果未知时保持发布锁，不会自动重做。" :
                "将本站从本机监听配置中停用；草稿、内容和历史保留，其他已发布站点保留。结果未知时保持发布锁，不会自动重做。", approval.Tls, approval.TransferLimits, approval.HttpsRedirect);
    }

    public async Task<WebsitePublicationView> ConfirmAsync(TerminalActor actor, string confirmation, bool confirmed, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (!confirmed) throw new ArgumentException("WEBSITE_PUBLICATION_EXPLICIT_CONFIRMATION_REQUIRED");
        var claims = Owned(protector, actor, confirmation);
        return (policy.SupportsTls || policy.SupportsTransferLimits) && repository is IWebsiteTlsPublicationRepository tls
            ? await tls.ConfirmTlsAsync(actor, claims, policy, ct => authorization.RequireAdministratorAsync(actor, ct), token)
            : await repository.ConfirmAsync(actor, claims, policy.Runtime, policy.ProtectedListeners,
                ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    public async Task<WebsitePublicationRegistrationView> ResolveAsync(TerminalActor actor, string confirmation, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        return await repository.ResolveAsync(actor, Owned(protector, actor, confirmation), ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    internal static WebsitePublicationPlanClaims Owned(IWebsitePublicationPlanProtector protector, TerminalActor actor, string confirmation)
    {
        var claims = protector.Verify(confirmation);
        if (claims.ActorSubject != actor.Subject || claims.LoginBinding != actor.LoginBinding)
            throw new UnauthorizedAccessException("WEBSITE_PUBLICATION_PLAN_OWNER_REQUIRED");
        return claims;
    }
}

/// <summary>Frozen approval facts, not Agent attestation. Trace changes do not change approval.</summary>
public sealed record WebsitePublicationApproval(Guid Id, Guid SiteId, Guid Key, string ActorSubject, string LoginBinding,
    long DraftVersion, long PublishedVersion, long HostVersion, string Action, string HostResourceId, string ContentRootId,
    string InstanceId, string TopologySha256, IReadOnlyList<SiteListener> Allocation, Guid RevisionId,
    string PreviousGeneration, string TargetGeneration, string BeforeSha256, string TargetSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteDraftTlsSnapshot? Tls = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteTransferLimits? TransferLimits = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteHttpsRedirect? HttpsRedirect = null)
{
    public static WebsitePublicationApproval From(WebsitePublicationCommand command, WebsitePublicationIntent intent)
    {
        var selected = WebsitePublicationData.Read(command.Action == "Publish" ? intent.TargetJson : intent.BeforeJson,
                command.Action == "Publish" ? intent.TargetSha256 : intent.BeforeSha256)
            .Single(site => site.Draft.SiteId == command.SiteId);
        return new(command.Id, command.SiteId, command.IdempotencyKey, command.ActorSubject, command.LoginBinding, command.DraftVersion,
            command.ExpectedPublishedVersion, command.ExpectedHostVersion, command.Action, command.Runtime.HostResourceId,
            command.Runtime.ContentRootId, command.Runtime.InstanceId, command.Runtime.TopologySha256, command.Runtime.Allocation,
            intent.DraftRevisionId, intent.PreviousGeneration, intent.TargetGeneration, intent.BeforeSha256, intent.TargetSha256, selected.Draft.Tls, selected.Draft.Routing.TransferLimits, selected.Draft.Routing.HttpsRedirect);
    }
    public string Serialize() => JsonSerializer.Serialize(this, WebsitePublicationData.Json);
    public static WebsitePublicationApproval Read(WebsitePublicationPlan row)
    {
        if (row.PlanJson.Length > 32768 || WebsiteDraftWrite.Hash(row.PlanJson) != row.PlanSha256) throw WebsitePublicationData.Invalid();
        try
        {
            var result = JsonSerializer.Deserialize<WebsitePublicationApproval>(row.PlanJson, WebsitePublicationData.Json) ?? throw WebsitePublicationData.Invalid();
            if (result.Serialize() != row.PlanJson || result.Id != row.Id || result.SiteId != row.SiteId || result.Key != row.IdempotencyKey ||
                result.ActorSubject != row.ActorSubject || result.LoginBinding != row.LoginBinding || result.RevisionId == Guid.Empty ||
                !WebsitePublicationData.Hex(result.PreviousGeneration) || !WebsitePublicationData.Hex(result.TargetGeneration) ||
                !WebsitePublicationData.Hex(result.BeforeSha256) || !WebsitePublicationData.Hex(result.TargetSha256)) throw WebsitePublicationData.Invalid();
            result.TransferLimits?.Validate();
            result.HttpsRedirect?.Validate();
            var command = result.Command(new(row.ActorSubject, null, [], row.LoginBinding, "plan-validation", null));
            if (command.Id != row.Id || command.RequestSha256 != row.RequestSha256) throw WebsitePublicationData.Invalid();
            if (result.Tls is { } tls)
            {
                _ = WebsiteDraftTls.RevisionDirectory(tls.CertificateId, tls.CertificateVersion, tls.PublicSha256);
                if (tls.Listeners is null || tls.Listeners.Count is < 1 or > 16) throw WebsitePublicationData.Invalid();
                var listeners = tls.Listeners.Select(StaticSiteConfiguration.NormalizeListener)
                    .OrderBy(listener => listener.Address, StringComparer.Ordinal).ThenBy(listener => listener.Port).ToArray();
                if (listeners.Distinct().Count() != listeners.Length || listeners.Any(listener => !result.Allocation.Contains(listener)))
                    throw WebsitePublicationData.Invalid();
                result = result with { Tls = tls with { Listeners = Array.AsReadOnly(listeners) } };
                if (result.Serialize() != row.PlanJson) throw WebsitePublicationData.Invalid();
            }
            return result;
        }
        catch (JsonException) { throw WebsitePublicationData.Invalid(); }
    }
    public WebsitePublicationCommand Command(TerminalActor actor) => WebsitePublicationCommand.Create(actor, Key, SiteId, DraftVersion,
        PublishedVersion, HostVersion, Action, WebsiteRuntimeBinding.Create(HostResourceId, ContentRootId, InstanceId, TopologySha256, Allocation));
}
