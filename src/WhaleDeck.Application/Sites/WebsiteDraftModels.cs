using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteDraftSnapshot(Guid SiteId, string DisplayName, string ContentRootId,
    StaticSiteDefinition Routing, long Version, long CatalogRevision, string State,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebsiteDraftTlsSnapshot? Tls = null);

public sealed record WebsiteDraftSaveReceipt(Guid SiteId, Guid RevisionId, long Version);

public sealed record WebsiteDraftWriteResult(WebsiteDraftSnapshot Draft, Guid RevisionId, bool Replayed);

/// <summary>Validated immutable command. This supplies neither a user permission nor a registered root capability.</summary>
public sealed class WebsiteDraftWrite
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string ActorSubject { get; }
    public string LoginBinding { get; }
    public string TraceId { get; }
    public Guid IdempotencyKey { get; }
    public string Action { get; }
    public long ExpectedVersion { get; }
    public string DisplayName { get; }
    public string ContentRootId { get; }
    public StaticSiteDefinition Routing { get; }
    public WebsiteDraftTlsChange? Tls { get; }
    public string RequestSha256 { get; }

    private WebsiteDraftWrite(TerminalActor actor, Guid key, string action, long version, string name,
        string root, StaticSiteDefinition routing, WebsiteDraftTlsChange? tls)
    {
        ActorSubject = actor.Subject; LoginBinding = actor.LoginBinding; TraceId = actor.TraceId;
        IdempotencyKey = key; Action = action; ExpectedVersion = version; DisplayName = name;
        ContentRootId = root; Routing = routing;
        Tls = tls;
        RequestSha256 = Hash(tls is null
            ? JsonSerializer.Serialize(new { ActorSubject, LoginBinding, IdempotencyKey, Action, ExpectedVersion, DisplayName, ContentRootId, Routing }, Json)
            : JsonSerializer.Serialize(new { ActorSubject, LoginBinding, IdempotencyKey, Action, ExpectedVersion, DisplayName, ContentRootId, Routing, Tls }, Json));
    }

    public static WebsiteDraftWrite Create(TerminalActor actor, Guid idempotencyKey, string action,
        long expectedVersion, string displayName, string contentRootId, StaticSiteDefinition routing, WebsiteDraftTlsChange? tls = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(routing);
        if (!Text(actor.Subject, 256) || !Text(actor.TraceId, 128) ||
            actor.LoginBinding is not { Length: 64 } || actor.LoginBinding.Any(c => !char.IsAsciiHexDigit(c)) ||
            idempotencyKey == Guid.Empty || action is not ("Create" or "Replace" or "DeleteDraft") ||
            expectedVersion < 0 || expectedVersion == long.MaxValue ||
            (action == "Create") != (expectedVersion == 0) || !Text(displayName, 96) ||
            !Root(contentRootId))
            throw Invalid();
        var normalized = StaticSiteConfiguration.Create([routing], []).Sites[0];
        normalized = normalized with { Listeners = Array.AsReadOnly(normalized.Listeners
            .OrderBy(listener => listener.Address, StringComparer.Ordinal).ThenBy(listener => listener.Port).ToArray()) };
        var selected = tls is null ? null : WebsiteDraftTls.Normalize(tls, normalized);
        WebsiteHttp01.RequireSelection(normalized, selected?.Listeners);
        WebsiteHttpsRedirect.RequireSelection(normalized, selected?.Listeners);
        return new(actor, idempotencyKey, action, expectedVersion, displayName, contentRootId, normalized, selected);
    }

    public static string SerializeSnapshot(WebsiteDraftSnapshot snapshot) => JsonSerializer.Serialize(snapshot, Json);

    public static WebsiteDraftSnapshot ReadSnapshot(string text, string expectedSha256)
    {
        if (text.Length > 32768 || Hash(text) != expectedSha256) throw Invalid();
        WebsiteDraftSnapshot snapshot;
        try { snapshot = JsonSerializer.Deserialize<WebsiteDraftSnapshot>(text, Json) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
        if (snapshot.SiteId == Guid.Empty || snapshot.Routing is null || snapshot.Routing.Id != snapshot.SiteId ||
            snapshot.Version < 1 || snapshot.CatalogRevision < 1 || snapshot.State is not ("Draft" or "DeletedDraft") ||
            snapshot.UpdatedAtUtc < snapshot.CreatedAtUtc || !Text(snapshot.DisplayName, 96) || !Root(snapshot.ContentRootId))
            throw Invalid();
        var routing = StaticSiteConfiguration.Create([snapshot.Routing], []).Sites[0];
        var selected = snapshot.Tls is null ? null : WebsiteDraftTls.Normalize(snapshot.Tls, routing);
        WebsiteHttp01.RequireSelection(routing, selected?.Listeners);
        WebsiteHttpsRedirect.RequireSelection(routing, selected?.Listeners);
        return snapshot with { Routing = routing, Tls = selected };
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Text(string? value, int maximum) => !string.IsNullOrEmpty(value) &&
        value.Length <= maximum && value == value.Trim() && !value.Any(char.IsControl);
    private static bool Root(string? value) => Text(value, 96) && char.IsAsciiLetterOrDigit(value![0]) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
    private static ArgumentException Invalid() => new("WEBSITE_DRAFT_INPUT_INVALID");
}
