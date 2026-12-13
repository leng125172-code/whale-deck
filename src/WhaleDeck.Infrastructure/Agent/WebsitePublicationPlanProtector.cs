using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Agent;

/// <summary>Backend approval only, purpose-separated from login, file plans and Agent capability keys.</summary>
public sealed class WebsitePublicationPlanProtector(IDataProtectionProvider provider) : IWebsitePublicationPlanProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("WhaleDeck.WebsitePublication.Confirmation.v1");
    public string Sign(WebsitePublicationPlanClaims claims)
    {
        Validate(claims);
        return _protector.Protect(JsonSerializer.Serialize(claims, WebsitePublicationData.Json));
    }
    public WebsitePublicationPlanClaims Verify(string confirmation)
    {
        if (string.IsNullOrEmpty(confirmation) || confirmation.Length > 8192) throw Invalid();
        try
        {
            var claims = JsonSerializer.Deserialize<WebsitePublicationPlanClaims>(_protector.Unprotect(confirmation), WebsitePublicationData.Json) ?? throw Invalid();
            Validate(claims); return claims;
        }
        catch (Exception error) when (error is CryptographicException or JsonException) { throw Invalid(); }
    }
    private static void Validate(WebsitePublicationPlanClaims claims)
    {
        if (claims.Id == Guid.Empty || !WebsitePublicationData.Hex(claims.PlanSha256) || claims.ExpiresAtUtc.Offset != TimeSpan.Zero ||
            claims.ExpiresAtUtc <= DateTimeOffset.UnixEpoch) throw Invalid();
        WebsitePublicationData.Actor(new(claims.ActorSubject, null, [], claims.LoginBinding, "plan-validation", null));
    }
    private static ArgumentException Invalid() => new("WEBSITE_PUBLICATION_CONFIRMATION_INVALID");
}
