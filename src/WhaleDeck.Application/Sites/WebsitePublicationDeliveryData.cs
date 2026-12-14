using System.Text;
using System.Text.Json;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Sites;

public interface IWebsiteCertificateRuntimeSealer
{
    WebsiteCertificateDeliveryEnvelope Seal(WebsiteCertificateDeliveryBinding binding, string chainPem, byte[] protectedKey, TimeProvider clock);
}

/// <summary>Canonical private persistence, separate from the public plan JSON and all API result types.</summary>
public static class WebsitePublicationDeliveryData
{
    public const int MaximumEnvelopeBytes = 2 * 1024 * 1024;

    public static WebsiteCertificateDeliveryBinding Binding(WebsitePublicationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var approval = WebsitePublicationApproval.Read(plan);
        if (approval.Action != "Publish" || approval.Tls is not { } tls) throw Invalid();
        var binding = new WebsiteCertificateDeliveryBinding(approval.ActorSubject, approval.LoginBinding, approval.Id,
            plan.RequestSha256, plan.PlanSha256, approval.HostResourceId, approval.ContentRootId, approval.InstanceId,
            approval.TopologySha256, approval.TargetGeneration, tls.CertificateId, tls.CertificateVersion, tls.PublicSha256,
            plan.CreatedAtUtc, plan.ExpiresAtUtc);
        binding.RequireCurrent(new AtCreation(plan.CreatedAtUtc));
        return binding;
    }

    public static WebsitePublicationDelivery Create(WebsitePublicationPlan plan, WebsiteCertificateDeliveryEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (Binding(plan) != envelope.Binding || envelope.CertificateChainPem is null ||
            envelope.CertificateChainPem.Length is < 1 or > WebsiteCertificateMaterial.MaximumChainPemCharacters ||
            envelope.Ciphertext is null || envelope.Ciphertext.Length is < 40 or > 22000) throw Invalid();
        var json = JsonSerializer.Serialize(envelope, WebsitePublicationData.Json);
        var row = new WebsitePublicationDelivery { PlanId = plan.Id, EnvelopeJson = json, EnvelopeSha256 = WebsiteDraftWrite.Hash(json),
            CreatedAtUtc = plan.CreatedAtUtc, ExpiresAtUtc = plan.ExpiresAtUtc };
        _ = Read(row, plan); return row;
    }

    /// <summary>Historical reads preserve the original deadline; callers must separately enforce current authority and expiry.</summary>
    public static WebsiteCertificateDeliveryEnvelope Read(WebsitePublicationDelivery row, WebsitePublicationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(row); ArgumentNullException.ThrowIfNull(plan);
        if (row.PlanId != plan.Id || row.CreatedAtUtc != plan.CreatedAtUtc || row.ExpiresAtUtc != plan.ExpiresAtUtc ||
            row.EnvelopeJson is null || row.EnvelopeJson.Length > MaximumEnvelopeBytes || Encoding.UTF8.GetByteCount(row.EnvelopeJson) is < 2 or > MaximumEnvelopeBytes ||
            WebsiteDraftWrite.Hash(row.EnvelopeJson) != row.EnvelopeSha256) throw Invalid();
        try
        {
            var envelope = JsonSerializer.Deserialize<WebsiteCertificateDeliveryEnvelope>(row.EnvelopeJson, WebsitePublicationData.Json);
            if (envelope is null || Binding(plan) != envelope.Binding || envelope.CertificateChainPem is null ||
                envelope.CertificateChainPem.Length is < 1 or > WebsiteCertificateMaterial.MaximumChainPemCharacters ||
                envelope.CertificateChainPem.Contains("PRIVATE KEY", StringComparison.Ordinal) || envelope.Ciphertext is null ||
                envelope.Ciphertext.Length is < 40 or > 22000 || JsonSerializer.Serialize(envelope, WebsitePublicationData.Json) != row.EnvelopeJson) throw Invalid();
            var bytes = Convert.FromBase64String(envelope.Ciphertext);
            if (bytes.Length is <= 29 or > 16413 || bytes[0] != 1 || Convert.ToBase64String(bytes) != envelope.Ciphertext) throw Invalid();
            return envelope;
        }
        catch (Exception error) when (error is JsonException or FormatException or ArgumentException)
        { throw Invalid(); }
    }

    private sealed class AtCreation(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private static InvalidOperationException Invalid() => new("WEBSITE_PUBLICATION_DELIVERY_INVALID");
}
