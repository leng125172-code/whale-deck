using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCertificateSnapshot(Guid Id, string DisplayName, string Origin, string State, long Version,
    WebsiteCertificateInformation Information, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);
public sealed record WebsiteCertificateEntry(WebsiteCertificateSnapshot Certificate, string KeyState);
public sealed record WebsiteCertificatePage(IReadOnlyList<WebsiteCertificateEntry> Items, Guid? NextAfter);
public sealed record WebsiteCertificateResult(WebsiteCertificateSnapshot Certificate, bool Replayed);
public sealed record WebsiteCertificateKeyBinding(string Owner, Guid Id, long Version, string PublicSha256);

public interface IWebsiteCertificateKeyProtector
{
    byte[] Protect(WebsiteCertificateKeyBinding binding, byte[] pkcs8);
    string State(WebsiteCertificateKeyBinding binding, byte[] protectedKey);
}

public sealed record WebsiteCertificateWrite(string Owner, string LoginBinding, string TraceId, Guid Key, Guid Id,
    long ExpectedVersion, string Action, string RequestSha256, string DisplayName, string Origin,
    string CertificateChainPem, string InformationJson, string PublicSha256, byte[]? ProtectedKey)
{
    public override string ToString() => "Website certificate write [private material redacted]";
}

public interface IWebsiteCertificateRepository
{
    Task<WebsiteCertificatePage> ListAsync(string owner, Guid? after, int take, CancellationToken token);
    Task<WebsiteCertificateEntry?> FindAsync(string owner, Guid id, CancellationToken token);
    Task<WebsiteCertificateResult?> FindChangeAsync(string owner, string login, Guid key, CancellationToken token);
    Task<WebsiteCertificateResult?> ReplayAsync(string owner, string login, Guid key, string requestSha256, CancellationToken token);
    Task<WebsiteCertificateResult> WriteAsync(WebsiteCertificateWrite command, Func<CancellationToken, Task> authorize, CancellationToken token);
}

/// <summary>Certificate storage only. Saving a certificate never changes a website listener.</summary>
public sealed class WebsiteCertificateManagement(WebsiteAuthorization authorization, IWebsiteCertificateRepository repository,
    IWebsiteCertificateKeyProtector protector, TimeProvider clock)
{
    public async Task<WebsiteCertificatePage> ListAsync(TerminalActor actor, Guid? after, int take, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (take is < 1 or > 100 || after == Guid.Empty) throw Invalid();
        var result = await repository.ListAsync(actor.Subject, after, take, token);
        await authorization.RequireAdministratorAsync(actor, token); return result;
    }

    public async Task<WebsiteCertificateEntry> GetAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (id == Guid.Empty) throw Invalid();
        var result = await repository.FindAsync(actor.Subject, id, token);
        await authorization.RequireAdministratorAsync(actor, token);
        return result ?? throw new KeyNotFoundException("WEBSITE_CERTIFICATE_NOT_FOUND");
    }

    public async Task<WebsiteCertificateResult> ReceiptAsync(TerminalActor actor, Guid key, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (key == Guid.Empty) throw Invalid();
        var result = await repository.FindChangeAsync(actor.Subject, actor.LoginBinding!, key, token);
        await authorization.RequireAdministratorAsync(actor, token);
        // Absence is not proof that a concurrent request cannot still commit.
        return result ?? throw new KeyNotFoundException("WEBSITE_CERTIFICATE_CHANGE_NOT_FOUND");
    }

    public async Task<WebsiteCertificateResult> ImportAsync(TerminalActor actor, Guid key, Guid id, long version,
        string displayName, string certificateChainPem, string privateKeyPem, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        Validate(key, id, version, displayName);
        if (certificateChainPem is null || privateKeyPem is null ||
            certificateChainPem.Length > WebsiteCertificateMaterial.MaximumChainPemCharacters ||
            privateKeyPem.Length > WebsiteCertificateMaterial.MaximumKeyPemCharacters) throw Invalid();
        // Only the digest is persisted. Neither the input nor a serialized private key enters history or audit.
        var request = RequestDigest(new { id, version, displayName, action = "Import", certificateChainPem, privateKeyPem });
        return await Save(actor, key, id, version, displayName, "Imported", request,
            () => WebsiteCertificateMaterial.ImportPem(certificateChainPem, privateKeyPem), token);
    }

    public async Task<WebsiteCertificateResult> SelfSignedAsync(TerminalActor actor, Guid key, Guid id, long version,
        string displayName, IReadOnlyList<string> names, WebsiteCertificateKeyAlgorithm algorithm, int days, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        Validate(key, id, version, displayName);
        if (names is null || names.Count is < 1 or > WebsiteCertificateMaterial.MaximumNames ||
            names.Any(name => name is null || name.Length > 255) || !Enum.IsDefined(algorithm) || days is < 1 or > 825) throw Invalid();
        var frozen = names.ToArray();
        var request = Digest(JsonSerializer.Serialize(new { id, version, displayName, action = "SelfSigned", names = frozen, algorithm, days }));
        return await Save(actor, key, id, version, displayName, "SelfSigned", request,
            () => WebsiteCertificateMaterial.CreateSelfSigned(frozen, algorithm, days, clock), token);
    }

    public async Task<WebsiteCertificateResult> DeleteAsync(TerminalActor actor, Guid key, Guid id, long version,
        bool confirmed, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        Validate(key, id, version, "delete");
        if (!confirmed || version == 0) throw Invalid();
        var request = Digest(JsonSerializer.Serialize(new { id, version, action = "Delete" }));
        return await repository.WriteAsync(new(actor.Subject, actor.LoginBinding!, actor.TraceId, key, id, version,
            "Delete", request, "", "", "", "", "", null), ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    private async Task<WebsiteCertificateResult> Save(TerminalActor actor, Guid key, Guid id, long version, string displayName,
        string origin, string request, Func<WebsiteCertificateMaterial> create, CancellationToken token)
    {
        var replay = await repository.ReplayAsync(actor.Subject, actor.LoginBinding!, key, request, token);
        await authorization.RequireAdministratorAsync(actor, token);
        if (replay is not null) return replay;
        using var material = create();
        token.ThrowIfCancellationRequested();
        return await repository.WriteAsync(ProtectMaterial(actor, key, id, version, displayName, origin, request, material, protector),
            ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    public static WebsiteCertificateWrite ProtectMaterial(TerminalActor actor, Guid key, Guid id, long version,
        string displayName, string origin, string request, WebsiteCertificateMaterial material, IWebsiteCertificateKeyProtector protector)
    {
        Validate(key, id, version, displayName);
        var information = JsonSerializer.Serialize(material.Information);
        if (Encoding.UTF8.GetByteCount(information) > 65536) throw Invalid();
        var pem = material.ExportCertificateChainPem();
        var publicSha = Digest(pem + "\n" + information);
        var plaintext = material.ExportPkcs8PrivateKey(); byte[] protectedKey;
        try { protectedKey = protector.Protect(new(actor.Subject, id, version + 1, publicSha), plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        return new(actor.Subject, actor.LoginBinding!, actor.TraceId, key, id, version,
            "Save", request, displayName.Trim(), origin, pem, information, publicSha, protectedKey);
    }

    private static void Validate(Guid key, Guid id, long version, string name)
    {
        if (key == Guid.Empty || id == Guid.Empty || version is < 0 or long.MaxValue || string.IsNullOrWhiteSpace(name) ||
            name.Length > 96 || name.Any(char.IsControl)) throw Invalid();
    }
    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string RequestDigest<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try { return Convert.ToHexStringLower(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private static ArgumentException Invalid() => new("WEBSITE_CERTIFICATE_INPUT_INVALID");
}
