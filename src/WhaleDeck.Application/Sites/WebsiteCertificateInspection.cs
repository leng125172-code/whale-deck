using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCertificatePublicMaterial(string Owner, Guid Id, long Version,
    string CertificateChainPem, string InformationJson, string PublicSha256)
{
    public override string ToString() => "Website certificate public material [omitted]";
}

public interface IWebsiteCertificatePublicReader
{
    Task<WebsiteCertificatePublicMaterial?> ReadAsync(string owner, Guid id, CancellationToken token);
}

public sealed record WebsiteCertificateInspectionResult(Guid CertificateId, long CertificateVersion,
    string PublicSha256, WebsiteCertificateChainReport Report);

public sealed record WebsiteOnlineInspectionResult(Guid CertificateId, long CertificateVersion,
    string PublicSha256, WebsiteCrlPathReport Report);

public interface IWebsiteCertificateRevocationStore
{
    Task RecordAsync(TerminalActor actor, WebsiteCertificatePublicMaterial material,
        Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class WebsiteCertificateInspection(WebsiteAuthorization authorization,
    IWebsiteCertificatePublicReader reader, WebsiteCertificateChainCheck checker)
{
    public async Task<WebsiteCertificateInspectionResult> CheckAsync(TerminalActor actor, Guid id,
        long expectedVersion, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (id == Guid.Empty || expectedVersion < 1) throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var before = await reader.ReadAsync(actor.Subject, id, token);
        await authorization.RequireAdministratorAsync(actor, token);
        if (before is null || before.Id != id || before.Owner != actor.Subject)
            throw new KeyNotFoundException("WEBSITE_CERTIFICATE_NOT_FOUND");
        if (before.Version != expectedVersion) throw Changed();
        var information = Information(before);
        WebsiteCertificateChainReport report;
        try { report = checker.Check(before.CertificateChainPem, token); }
        catch (WebsiteCertificateException) { throw InvalidMaterial(); }
        if (report.LeafSha256 != information.Sha256) throw InvalidMaterial();
        var after = await reader.ReadAsync(actor.Subject, id, token);
        await authorization.RequireAdministratorAsync(actor, token);
        if (before != after) throw Changed();
        token.ThrowIfCancellationRequested();
        return new(id, expectedVersion, before.PublicSha256, report);
    }

    public async Task<WebsiteOnlineInspectionResult> CheckOnlineAsync(TerminalActor actor, Guid id,
        long expectedVersion, WebsiteCrlPathCheck online, IWebsiteCertificateRevocationStore revocations, CancellationToken token)
    {
        var snapshot = await CheckAsync(actor, id, expectedVersion, token);
        var material = await Current(token);
        WebsiteCrlPathReport report;
        try
        {
            report = await online.CheckAsync(material.CertificateChainPem, async ct =>
            {
                if (await Current(ct) != material) throw Changed();
            }, token);
        }
        catch (WebsiteCertificateException) { throw InvalidMaterial(); }
        if (await Current(token) != material || report.Local.LeafSha256 != snapshot.Report.LeafSha256) throw Changed();
        token.ThrowIfCancellationRequested();
        if (report.Status == "Revoked")
        {
            await revocations.RecordAsync(actor, material, ct => authorization.RequireAdministratorAsync(actor, ct), token);
            if (await Current(token) != material) throw Changed();
        }
        return new(id, expectedVersion, snapshot.PublicSha256, report);

        async Task<WebsiteCertificatePublicMaterial> Current(CancellationToken ct)
        {
            await authorization.RequireAdministratorAsync(actor, ct);
            var value = await reader.ReadAsync(actor.Subject, id, ct);
            await authorization.RequireAdministratorAsync(actor, ct);
            if (value is null || value.Owner != actor.Subject || value.Id != id || value.Version != expectedVersion ||
                value.PublicSha256 != snapshot.PublicSha256 || Information(value).Sha256 != snapshot.Report.LeafSha256) throw Changed();
            return value;
        }
    }

    private static WebsiteCertificateInformation Information(WebsiteCertificatePublicMaterial material)
    {
        if (material.CertificateChainPem is null || material.InformationJson is null ||
            material.CertificateChainPem.Length > WebsiteCertificateMaterial.MaximumChainPemCharacters ||
            Encoding.UTF8.GetByteCount(material.InformationJson) > 65536 ||
            WebsiteCertificateManagement.Digest(material.CertificateChainPem + "\n" + material.InformationJson) != material.PublicSha256)
            throw InvalidMaterial();
        try
        {
            return JsonSerializer.Deserialize<WebsiteCertificateInformation>(material.InformationJson) ?? throw InvalidMaterial();
        }
        catch (JsonException) { throw InvalidMaterial(); }
    }

    private static InvalidOperationException Changed() => new("WEBSITE_CERTIFICATE_CHANGED");
    private static InvalidOperationException InvalidMaterial() => new("WEBSITE_CERTIFICATE_PUBLIC_MATERIAL_INVALID");
}
