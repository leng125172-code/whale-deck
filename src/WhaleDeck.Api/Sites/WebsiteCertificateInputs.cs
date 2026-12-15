using System.Text.Json.Serialization;

namespace WhaleDeck.Api.Sites;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WebsiteCertificateImportBody
{
    [JsonRequired] public required string DisplayName { get; init; }
    [JsonRequired] public long ExpectedVersion { get; init; }
    [JsonRequired] public required string CertificateChainPem { get; init; }
    [JsonRequired] public required string PrivateKeyPem { get; init; }
    public override string ToString() => "Website certificate import [private material redacted]";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteCertificateSelfSignedBody([property: JsonRequired] string DisplayName,
    [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] string[] Names,
    [property: JsonRequired] string Algorithm, [property: JsonRequired] int Days);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteCertificateDeleteBody([property: JsonRequired] long ExpectedVersion, [property: JsonRequired] bool Confirmed);

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record WebsiteCertificateOnlineBody([property: JsonRequired] long ExpectedVersion, [property: JsonRequired] bool Confirmed);
