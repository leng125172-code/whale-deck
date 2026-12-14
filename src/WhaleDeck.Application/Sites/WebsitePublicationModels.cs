using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Sites;

public sealed class WebsiteRuntimeBinding
{
    public string HostResourceId { get; }
    public string ContentRootId { get; }
    public string InstanceId { get; }
    public string TopologySha256 { get; }
    public IReadOnlyList<SiteListener> Allocation { get; }
    private WebsiteRuntimeBinding(string host, string root, string instance, StaticSiteRuntimePlan plan)
    {
        HostResourceId = host; ContentRootId = root; InstanceId = instance; TopologySha256 = plan.TopologySha256;
        Allocation = Array.AsReadOnly(plan.Bindings.Select(binding => binding.Host).ToArray());
    }
    public static WebsiteRuntimeBinding Create(string hostResourceId, string contentRootId, string instanceId,
        string topologySha256, IReadOnlyList<SiteListener> allocation)
    {
        if (!WebsitePublicationData.Resource(hostResourceId) || !WebsitePublicationData.Resource(contentRootId) ||
            !WebsitePublicationData.Hex(instanceId) || allocation is null || allocation.Count == 0) throw WebsitePublicationData.Invalid();
        var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), allocation);
        if (plan.TopologySha256 != topologySha256) throw WebsitePublicationData.Invalid();
        return new(hostResourceId, contentRootId, instanceId, plan);
    }
}

/// <summary>A server-bound request, never a root capability or a browser-selected runtime.</summary>
public sealed class WebsitePublicationCommand
{
    public Guid Id { get; }
    public Guid IdempotencyKey { get; }
    public string ActorSubject { get; }
    public string LoginBinding { get; }
    public string TraceId { get; }
    public Guid SiteId { get; }
    public long DraftVersion { get; }
    public long ExpectedPublishedVersion { get; }
    public long ExpectedHostVersion { get; }
    public string Action { get; }
    public WebsiteRuntimeBinding Runtime { get; }
    public string RequestSha256 { get; }
    private WebsitePublicationCommand(TerminalActor actor, Guid key, Guid siteId, long draftVersion,
        long publishedVersion, long hostVersion, string action, WebsiteRuntimeBinding runtime)
    {
        ActorSubject = actor.Subject; LoginBinding = actor.LoginBinding; TraceId = actor.TraceId;
        IdempotencyKey = key; SiteId = siteId; DraftVersion = draftVersion; ExpectedPublishedVersion = publishedVersion;
        ExpectedHostVersion = hostVersion; Action = action; Runtime = runtime;
        RequestSha256 = WebsiteDraftWrite.Hash(JsonSerializer.Serialize(new { ActorSubject, LoginBinding, IdempotencyKey,
            SiteId, DraftVersion, ExpectedPublishedVersion, ExpectedHostVersion, Action, Runtime }, WebsitePublicationData.Json));
        Id = new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            "whaledeck-website-publication-v1:" + ActorSubject + ":" + LoginBinding + ":" + key.ToString("N"))).AsSpan(0, 16));
    }
    public static WebsitePublicationCommand Create(TerminalActor actor, Guid key, Guid siteId, long draftVersion,
        long expectedPublishedVersion, long expectedHostVersion, string action, WebsiteRuntimeBinding runtime)
    {
        ArgumentNullException.ThrowIfNull(actor); ArgumentNullException.ThrowIfNull(runtime);
        FileManagementService.ValidateActor(actor);
        if (!BffSessionValidation.ValidBinding(actor.LoginBinding) || key == Guid.Empty || siteId == Guid.Empty ||
            draftVersion < 1 || draftVersion == long.MaxValue || expectedPublishedVersion < 0 || expectedPublishedVersion == long.MaxValue ||
            expectedHostVersion < 0 || expectedHostVersion == long.MaxValue || action is not ("Publish" or "Unpublish"))
            throw WebsitePublicationData.Invalid();
        return new(actor, key, siteId, draftVersion, expectedPublishedVersion, expectedHostVersion, action, runtime);
    }
}

public sealed record WebsitePublicationSite(Guid DraftRevisionId, WebsiteDraftSnapshot Draft);
public sealed record WebsitePublicationReceipt(Guid OperationId, string RuntimeInstanceId, string PreviousGeneration,
    string TargetGeneration, string TopologySha256, string Outcome);
public sealed record WebsitePublicationView(Guid Id, Guid SiteId, string Action, string State, long Version,
    long ExpectedPublishedVersion, long ExpectedHostVersion, string? ResultCode, bool Replayed);
public sealed record WebsitePublicationLease(WebsitePublicationIntent Intent, Guid Token, long? ApprovedDraftVersion = null);

/// <summary>Bounded canonical manifests and fixed receipt validation; contains no actual Agent calls.</summary>
public static class WebsitePublicationData
{
    public static readonly string Bootstrap = new('0', 64);
    public static JsonSerializerOptions Json { get; } = CreateJson();
    private static JsonSerializerOptions CreateJson()
    { var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.MakeReadOnly(populateMissingResolver: true); return options; }
    public static string Serialize(IReadOnlyList<WebsitePublicationSite> sites)
    {
        ArgumentNullException.ThrowIfNull(sites);
        if (sites.Count > 512 || sites.Any(site => site is null || site.Draft is null || site.DraftRevisionId == Guid.Empty) ||
            sites.Select(site => site.Draft.SiteId).Distinct().Count() != sites.Count) throw Invalid();
        var normalized = sites.OrderBy(site => site.Draft.SiteId).Select(site => new WebsitePublicationSite(site.DraftRevisionId,
            WebsiteDraftWrite.ReadSnapshot(WebsiteDraftWrite.SerializeSnapshot(site.Draft), WebsiteDraftWrite.Hash(WebsiteDraftWrite.SerializeSnapshot(site.Draft))))).ToArray();
        if (normalized.Any(site => site.Draft.State != "Draft")) throw Invalid();
        _ = StaticSiteConfiguration.Create(normalized.Select(site => site.Draft.Routing).ToArray(), []);
        var result = JsonSerializer.Serialize(normalized, Json);
        if (Encoding.UTF8.GetByteCount(result) > 4 * 1024 * 1024) throw Invalid();
        return result;
    }
    public static WebsitePublicationSite[] Read(string text, string hash)
    {
        if (text is null || text.Length > 4 * 1024 * 1024 || WebsiteDraftWrite.Hash(text) != hash) throw Invalid();
        try
        {
            var sites = JsonSerializer.Deserialize<WebsitePublicationSite[]>(text, Json) ?? throw Invalid();
            if (Serialize(sites) != text) throw Invalid();
            return sites;
        }
        catch (JsonException) { throw Invalid(); }
    }
    public static StaticSiteRuntimePlan Plan(IReadOnlyList<WebsitePublicationSite> sites, IReadOnlyList<SiteListener> allocation,
        IReadOnlyList<SiteListener> protectedListeners)
    {
        // Fail before queueing; the existing Agent contract cannot carry TLS key revisions yet.
        if (sites.Any(site => site.Draft.Tls is not null)) throw new InvalidOperationException("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE");
        return ApprovalPlan(sites, allocation, protectedListeners);
    }
    public static StaticSiteRuntimePlan ApprovalPlan(IReadOnlyList<WebsitePublicationSite> sites, IReadOnlyList<SiteListener> allocation,
        IReadOnlyList<SiteListener> protectedListeners)
    {
        // Compile public references without decrypting keys. Execution remains a separate guarded path.
        _ = Serialize(sites);
        var runtime = StaticSiteRuntimePlan.CreateAllocated(
            StaticSiteConfiguration.Create(sites.Select(site => site.Draft.Routing).ToArray(), protectedListeners), allocation);
        return runtime.WithTlsReferences(sites.Where(site => site.Draft.Tls is not null)
            .Select(site => new SiteTlsReferenceBinding(site.Draft.SiteId, site.Draft.Tls!)).ToArray());
    }
    public static SiteListener[] Allocation(WebsitePublicationIntent intent)
    {
        var result = JsonSerializer.Deserialize<SiteListener[]>(intent.AllocationJson, Json) ?? throw Invalid();
        var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), result);
        if (plan.TopologySha256 != intent.TopologySha256) throw Invalid();
        return result;
    }
    public static void RequireReceipt(WebsitePublicationIntent intent, WebsitePublicationReceipt receipt)
    {
        if (receipt.OperationId != intent.Id || receipt.RuntimeInstanceId != intent.RuntimeInstanceId ||
            receipt.PreviousGeneration != intent.PreviousGeneration || receipt.TargetGeneration != intent.TargetGeneration ||
            receipt.TopologySha256 != intent.TopologySha256 || receipt.Outcome is not ("Applied" or "Restored" or "Unknown")) throw Invalid();
    }
    public static void Reservations(StaticSiteDefinition candidate, IEnumerable<WebsitePublicationSite> others, IReadOnlyList<SiteListener> protectedListeners)
    {
        foreach (var peer in others.Where(site => site.Draft.SiteId != candidate.Id))
            _ = StaticSiteConfiguration.Create([candidate, peer.Draft.Routing], protectedListeners);
    }
    public static void Actor(TerminalActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        FileManagementService.ValidateActor(actor);
        if (!BffSessionValidation.ValidBinding(actor.LoginBinding))
            throw new UnauthorizedAccessException("WEBSITE_PUBLICATION_CURRENT_LOGIN_REQUIRED");
    }
    public static bool Hex(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    public static bool Resource(string? value) => value is { Length: > 0 and <= 96 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
    public static ArgumentException Invalid() => new("WEBSITE_PUBLICATION_BINDING_INVALID");
}
