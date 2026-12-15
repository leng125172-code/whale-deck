using System.Text.Json.Serialization;

namespace WhaleDeck.Api.Sites;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteListenerBody([property: JsonRequired] string Address, [property: JsonRequired] int Port);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteTlsBody([property: JsonRequired] Guid CertificateId, [property: JsonRequired] long CertificateVersion,
    [property: JsonRequired] WebsiteListenerBody[] Listeners);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteTransferLimitsBody([property: JsonRequired] int MaxConcurrentRequests,
    [property: JsonRequired] int DownloadKiBPerSecond);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteHttpsRedirectBody([property: JsonRequired] string Hostname, [property: JsonRequired] int Port,
    [property: JsonRequired] int StatusCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteDraftBody([property: JsonRequired] string DisplayName, [property: JsonRequired] WebsiteListenerBody[] Listeners,
    [property: JsonRequired] string[] Hostnames, [property: JsonRequired] bool IsDefault, [property: JsonRequired] long ExpectedVersion,
    WebsiteTlsBody? Tls = null, bool AllowHttp01 = false, WebsiteTransferLimitsBody? TransferLimits = null, WebsiteHttpsRedirectBody? HttpsRedirect = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteHomepageBody([property: JsonRequired] long PublishedVersion,
    [property: JsonRequired] int ListenerIndex, [property: JsonRequired] int HostnameIndex);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteVersionBody([property: JsonRequired] long ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsitePlanBody([property: JsonRequired] long DraftVersion, [property: JsonRequired] long PublishedVersion,
    [property: JsonRequired] long HostVersion, [property: JsonRequired] string Action);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteConfirmBody([property: JsonRequired] string Confirmation, [property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteResolveBody([property: JsonRequired] string Confirmation);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteAvailabilityBody([property: JsonRequired] long PublishedVersion, [property: JsonRequired] long Revision,
    [property: JsonRequired] int ListenerIndex, [property: JsonRequired] int HostnameIndex, [property: JsonRequired] bool Enabled);
