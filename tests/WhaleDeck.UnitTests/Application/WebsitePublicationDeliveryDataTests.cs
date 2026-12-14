using System.Text.Json;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsitePublicationDeliveryDataTests
{
    [Fact]
    public void PrivatePersistenceKeepsTheOriginalPackageAndDoesNotAddSecretsToThePublicPlan()
    {
        using var fixture = new Fixture();
        var binding = WebsitePublicationDeliveryData.Binding(fixture.Plan);
        var envelope = fixture.Cipher.Seal(binding, fixture.Material, TimeProvider.System);
        var row = WebsitePublicationDeliveryData.Create(fixture.Plan, envelope);
        Assert.Equal(envelope, WebsitePublicationDeliveryData.Read(row, fixture.Plan));
        Assert.Equal(fixture.Plan.ExpiresAtUtc, envelope.Binding.ExpiresAtUtc);
        Assert.DoesNotContain(envelope.Ciphertext, JsonSerializer.Serialize(fixture.Plan), StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", row.EnvelopeJson, StringComparison.Ordinal);
        Assert.Equal("Website publication delivery [private context redacted]", row.ToString());
    }

    [Fact]
    public void HistoricalReadsDoNotRenewOrReencryptAnExpiredPackage()
    {
        using var fixture = new Fixture();
        var envelope = fixture.Cipher.Seal(WebsitePublicationDeliveryData.Binding(fixture.Plan), fixture.Material, TimeProvider.System);
        var row = WebsitePublicationDeliveryData.Create(fixture.Plan, envelope);
        fixture.Plan.State = "Expired"; fixture.Plan.SettledAtUtc = fixture.Plan.ExpiresAtUtc;
        Assert.Equal(envelope.Ciphertext, WebsitePublicationDeliveryData.Read(row, fixture.Plan).Ciphertext);
        Assert.Throws<InvalidOperationException>(() => fixture.Cipher.Open(envelope.Binding, envelope, new At(fixture.Plan.ExpiresAtUtc)));
    }

    [Fact]
    public void APackageCannotMoveBetweenPlansOrChangeItsDeadlines()
    {
        using var first = new Fixture(); using var peer = new Fixture();
        var envelope = first.Cipher.Seal(WebsitePublicationDeliveryData.Binding(first.Plan), first.Material, TimeProvider.System);
        var row = WebsitePublicationDeliveryData.Create(first.Plan, envelope);
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Read(row, peer.Plan));
        var wrong = envelope with { Binding = envelope.Binding with { ExpiresAtUtc = envelope.Binding.ExpiresAtUtc.AddMinutes(1) } };
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Create(first.Plan, wrong));
        var changed = new WebsitePublicationDelivery { PlanId = row.PlanId, CreatedAtUtc = row.CreatedAtUtc.AddTicks(1),
            ExpiresAtUtc = row.ExpiresAtUtc, EnvelopeJson = row.EnvelopeJson, EnvelopeSha256 = row.EnvelopeSha256 };
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Read(changed, first.Plan));
    }

    [Fact]
    public void HashUnknownPropertiesAndNoncanonicalCiphertextAreRejected()
    {
        using var fixture = new Fixture();
        var envelope = fixture.Cipher.Seal(WebsitePublicationDeliveryData.Binding(fixture.Plan), fixture.Material, TimeProvider.System);
        var row = WebsitePublicationDeliveryData.Create(fixture.Plan, envelope);
        var extra = JsonNode.Parse(row.EnvelopeJson)!.AsObject(); extra["ignored"] = true;
        var json = extra.ToJsonString(WebsitePublicationData.Json);
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Read(Copy(json), fixture.Plan));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Read(Copy(row.EnvelopeJson, new('0', 64)), fixture.Plan));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Create(fixture.Plan, envelope with { Ciphertext = envelope.Ciphertext + "\n" }));
        WebsitePublicationDelivery Copy(string data, string? sha = null) => new()
        { PlanId = row.PlanId, CreatedAtUtc = row.CreatedAtUtc, ExpiresAtUtc = row.ExpiresAtUtc, EnvelopeJson = data, EnvelopeSha256 = sha ?? WebsiteDraftWrite.Hash(data) };
    }

    [Fact]
    public void OversizedAndPlaintextKeyFieldsCannotEnterPersistence()
    {
        using var fixture = new Fixture();
        var envelope = fixture.Cipher.Seal(WebsitePublicationDeliveryData.Binding(fixture.Plan), fixture.Material, TimeProvider.System);
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Create(fixture.Plan,
            envelope with { CertificateChainPem = new('x', WebsiteCertificateMaterial.MaximumChainPemCharacters + 1) }));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Create(fixture.Plan, envelope with { Ciphertext = new('A', 22001) }));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Create(fixture.Plan,
            envelope with { CertificateChainPem = "-----BEGIN PRIVATE KEY-----" }));
    }

    [Fact]
    public void HttpPlansKeepTheirOriginalFormatAndHaveNoPrivateDelivery()
    {
        using var fixture = new Fixture(tls: false);
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDeliveryData.Binding(fixture.Plan));
        Assert.DoesNotContain("tls", fixture.Plan.PlanJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("delivery", JsonSerializer.Serialize(fixture.Plan), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private sealed class Fixture : IDisposable
    {
        internal WebsiteCertificateMaterial Material { get; } = WebsiteCertificateMaterial.CreateSelfSigned(["one.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        internal WebsiteCertificateDeliveryCipher Cipher { get; } = new(new byte[32]);
        internal WebsitePublicationPlan Plan { get; }
        internal Fixture(bool tls = true)
        {
            var now = DateTimeOffset.UtcNow; var site = Guid.NewGuid(); var listeners = new SiteListener[] { new("127.0.0.1", 18443) };
            var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(site, listeners, ["one.example"])], []));
            var config = StaticSiteTlsConfiguration.Create(runtime, [new(site, listeners, Guid.NewGuid(), 1, Material)], now);
            var certificate = config.Bindings.Single().Certificate;
            var actor = new TerminalActor("owner", null, [], BffSessionValidation.Binding(new('a', 64)), "delivery-data", null);
            var binding = WebsiteRuntimeBinding.Create("site-host", "sites", new('a', 64), runtime.TopologySha256, listeners);
            var command = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), site, 1, 0, 0, "Publish", binding);
            var approval = new WebsitePublicationApproval(command.Id, site, command.IdempotencyKey, actor.Subject, actor.LoginBinding!,
                1, 0, 0, "Publish", binding.HostResourceId, binding.ContentRootId, binding.InstanceId, binding.TopologySha256,
                binding.Allocation, Guid.NewGuid(), WebsitePublicationData.Bootstrap, tls ? config.Generation : runtime.Generation,
                WebsiteDraftWrite.Hash("[]"), new('a', 64), tls ? new(certificate.Id, 1, certificate.PublicSha256, listeners) : null);
            var json = approval.Serialize();
            Plan = new() { Id = command.Id, SiteId = site, IdempotencyKey = command.IdempotencyKey, ActorSubject = actor.Subject,
                LoginBinding = actor.LoginBinding!, RequestSha256 = command.RequestSha256, PlanJson = json, PlanSha256 = WebsiteDraftWrite.Hash(json),
                CreatedAtUtc = now, ExpiresAtUtc = now.AddMinutes(5) };
        }
        public void Dispose() { Cipher.Dispose(); Material.Dispose(); }
    }
}
