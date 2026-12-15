using System.Text.Json;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteCertificateInspectionTests
{
    [Fact]
    public async Task CheckReturnsPublicVersionBoundReportAndReadsTheSourceAgain()
    {
        var f = new Fixture();
        var result = await f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default);
        Assert.Equal(f.Material.Id, result.CertificateId); Assert.Equal(1, result.CertificateVersion);
        Assert.Equal(f.Material.PublicSha256, result.PublicSha256);
        Assert.Equal(f.Fingerprint, result.Report.LeafSha256);
        Assert.False(result.Report.SystemChainTrusted); Assert.Equal("Unknown", result.Report.RevocationStatus);
        Assert.Equal(2, f.Reader.Reads); Assert.Equal(3, f.Identity.Calls);
        var json = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("PRIVATE KEY", json); Assert.DoesNotContain("CertificateChainPem", json);
        Assert.DoesNotContain("Owner", json); Assert.DoesNotContain("InformationJson", json);
    }

    [Theory]
    [InlineData("role-before", 0)]
    [InlineData("session-before", 0)]
    [InlineData("role-after-first-read", 1)]
    [InlineData("session-after-first-read", 1)]
    [InlineData("role-after-check", 2)]
    [InlineData("session-after-check", 2)]
    public async Task CurrentRoleAndLoginAreRequiredBeforeAndAfterChecking(string mode, int reads)
    {
        var f = new Fixture();
        void Revoke() { if (mode.StartsWith("role", StringComparison.Ordinal)) f.Identity.Administrator = false; else f.Login.Active = false; }
        if (reads == 0) Revoke();
        else f.Reader.AfterRead = count => { if (count == reads) Revoke(); };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default));
        Assert.Equal(reads, f.Reader.Reads);
    }

    [Fact]
    public async Task UnknownAndOtherOwnerCertificatesDoNotProduceAReport()
    {
        var f = new Fixture(); f.Reader.Material = null;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default));
        f.Reader.Material = f.Material with { Owner = "peer" };
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default));
        f.Reader.Material = f.Material with { Id = Guid.NewGuid() };
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("deleted")]
    [InlineData("owner")]
    [InlineData("public-bytes")]
    public async Task ReplacementDeletionAndSourceChangesDiscardTheComputedResult(string mode)
    {
        var f = new Fixture();
        f.Reader.AfterRead = count =>
        {
            if (count != 1) return;
            f.Reader.Material = mode switch
            {
                "version" => f.Material with { Version = 2 },
                "deleted" => null,
                "owner" => f.Material with { Owner = "peer" },
                _ => f.Material with { CertificateChainPem = f.Material.CertificateChainPem + "\n" }
            };
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, default));
        Assert.Equal("WEBSITE_CERTIFICATE_CHANGED", error.Message); Assert.Equal(2, f.Reader.Reads);
    }

    [Fact]
    public async Task StaleExpectedVersionIsRefusedBeforeChecking()
    {
        var f = new Fixture();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 2, default));
        Assert.Equal("WEBSITE_CERTIFICATE_CHANGED", error.Message); Assert.Equal(1, f.Reader.Reads);
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("json")]
    [InlineData("fingerprint")]
    [InlineData("pem")]
    public async Task CorruptPublicMaterialFailsWithoutReturningStoredInput(string mode)
    {
        var f = new Fixture(); var material = f.Material;
        if (mode == "digest") material = material with { PublicSha256 = new string('0', 64) };
        if (mode == "json") material = material with { InformationJson = "{synthetic-public-data" };
        if (mode == "fingerprint") material = material with { InformationJson = material.InformationJson.Replace(f.Fingerprint, new string('0', 64), StringComparison.Ordinal) };
        if (mode == "pem") material = material with { CertificateChainPem = "synthetic-invalid-stored-public-material" };
        if (mode != "digest") material = material with { PublicSha256 = WebsiteCertificateManagement.Digest(material.CertificateChainPem + "\n" + material.InformationJson) };
        f.Reader.Material = material;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service().CheckAsync(f.Actor, material.Id, 1, default));
        Assert.Equal("WEBSITE_CERTIFICATE_PUBLIC_MATERIAL_INVALID", error.Message); Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task CancellationBeforeAndDuringInspectionNeverReturnsAResult()
    {
        var f = new Fixture(); using var stop = new CancellationTokenSource(); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, 1, stop.Token));
        Assert.Equal(0, f.Reader.Reads);
        using var during = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service(new CancelClock(during))
            .CheckAsync(f.Actor, f.Material.Id, 1, during.Token));
        Assert.Equal(1, f.Reader.Reads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task InvalidVersionIsRejectedBeforeReading(long version)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service().CheckAsync(f.Actor, f.Material.Id, version, default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service().CheckAsync(f.Actor, Guid.Empty, 1, default));
        Assert.Equal(0, f.Reader.Reads);
    }

    private sealed class CancelClock(CancellationTokenSource stop) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() { stop.Cancel(); return DateTimeOffset.UtcNow; }
    }
    private sealed class Fixture
    {
        public TerminalActor Actor { get; } = new("owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "certificate-inspection", null);
        public Identity Identity { get; } = new();
        public Login Login { get; } = new();
        public Reader Reader { get; } = new();
        public WebsiteCertificatePublicMaterial Material { get; }
        public string Fingerprint { get; }
        public Fixture()
        {
            using var certificate = WebsiteCertificateMaterial.CreateSelfSigned(["inspection.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, TimeProvider.System);
            var pem = certificate.ExportCertificateChainPem(); var json = JsonSerializer.Serialize(certificate.Information);
            Material = new(Actor.Subject, Guid.NewGuid(), 1, pem, json, WebsiteCertificateManagement.Digest(pem + "\n" + json));
            Fingerprint = certificate.Information.Sha256; Reader.Material = Material;
        }
        public WebsiteCertificateInspection Service(TimeProvider? clock = null) => new(new(Identity, Login, TimeProvider.System), Reader, new(clock ?? TimeProvider.System));
    }
    private sealed class Reader : IWebsiteCertificatePublicReader
    {
        public WebsiteCertificatePublicMaterial? Material { get; set; }
        public Action<int>? AfterRead { get; set; }
        public int Reads { get; private set; }
        public Task<WebsiteCertificatePublicMaterial?> ReadAsync(string owner, Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Reads++; var result = Material; AfterRead?.Invoke(Reads);
            return Task.FromResult(result);
        }
    }
    private sealed class Identity : IPrivilegedIdentityDirectory
    {
        public bool Administrator { get; set; } = true;
        public int Calls { get; private set; }
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls++;
            return Task.FromResult(new CurrentUserDto(subject, name, [], Administrator, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
    private sealed class Login : ILoginSessionRegistry
    {
        public bool Active { get; set; } = true;
        public Task<bool> IsActiveAsync(string subject, string loginBinding, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(Active); }
    }
}
