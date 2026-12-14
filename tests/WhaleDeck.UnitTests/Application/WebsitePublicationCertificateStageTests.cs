using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsitePublicationCertificateStageTests
{
    [Fact]
    public void StageBindsCommittedApprovalAndKeepsExecutionAndPublicPlansSeparate()
    {
        using var f = new Fixture(); var stage = f.Create();
        Assert.Equal(WebsitePublicationDeliveryData.Binding(f.Plan), stage.Expected);
        Assert.Equal(f.Delivery.EnvelopeJson, stage.DeliveryJson);
        Assert.DoesNotContain(stage.Envelope.Ciphertext, stage.PlanJson, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", stage.DeliveryJson, StringComparison.Ordinal);
        Assert.DoesNotContain(stage.Envelope.Ciphertext, stage.ToString(), StringComparison.Ordinal);
        var request = WebsitePublicationWire.CertificateStage(stage);
        Assert.True(WebsiteCertificateStageBinding.IsValid(request));
        var hash = WebsitePublicationBinding.Hash(request); request.DeliverySha256 = new('a', 64);
        Assert.NotEqual(hash, WebsitePublicationBinding.Hash(request));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDispatch.Create(f.Actor, f.Lease, f.Policy));
        stage.RequireReceipt(new(stage.Expected.OperationId, stage.Expected.InstanceId, stage.Expected.TargetGeneration,
            stage.Expected.CertificateId, stage.Expected.CertificateVersion, stage.Expected.PublicSha256, "Stored"));
        Assert.Throws<InvalidOperationException>(() => stage.RequireReceipt(new(stage.Expected.OperationId, stage.Expected.InstanceId,
            stage.Expected.TargetGeneration, stage.Expected.CertificateId, stage.Expected.CertificateVersion, stage.Expected.PublicSha256, "Applied")));
    }

    [Theory]
    [InlineData("Queued")]
    [InlineData("Unknown")]
    [InlineData("Applied")]
    public void OnlyTheCurrentExecutingLeaseMayStage(string state)
    {
        using var f = new Fixture(); f.Lease.Intent.State = state;
        Reject(() => f.Create());
    }

    [Fact]
    public void ForeignPlanLeaseActorAndExpiredDeadlinesAreRefused()
    {
        using var f = new Fixture(); using var peer = new Fixture();
        Reject(() => WebsitePublicationCertificateStage.Create(f.Actor, f.Lease, f.Policy, peer.Plan, f.Delivery, TimeProvider.System));
        Reject(() => WebsitePublicationCertificateStage.Create(f.Actor with { LoginBinding = new('B', 64) }, f.Lease, f.Policy, f.Plan, f.Delivery, TimeProvider.System));
        Reject(() => WebsitePublicationCertificateStage.Create(f.Actor, f.Lease with { Token = Guid.NewGuid() }, f.Policy, f.Plan, f.Delivery, TimeProvider.System));
        var stage = f.Create(); Assert.Throws<InvalidOperationException>(() => stage.RequireCurrent(new At(f.Lease.Intent.LeaseExpiresAtUtc!.Value)));
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationCertificateStage.Create(f.Actor, f.Lease, f.Policy, f.Plan, f.Delivery, new At(f.Plan.ExpiresAtUtc)));
        f.Plan.State = "Ready"; Assert.Throws<InvalidOperationException>(() => f.Create());
    }

    [Fact]
    public void AChangedEnvelopeCannotSupplyItsOwnExpectedBinding()
    {
        using var f = new Fixture(); var envelope = WebsitePublicationDeliveryData.Read(f.Delivery, f.Plan);
        var changed = envelope with { Binding = envelope.Binding with { PlanSha256 = new('a', 64) } };
        var json = JsonSerializer.Serialize(changed, WebsitePublicationData.Json);
        var delivery = new WebsitePublicationDelivery { PlanId = f.Plan.Id, CreatedAtUtc = f.Plan.CreatedAtUtc,
            ExpiresAtUtc = f.Plan.ExpiresAtUtc, EnvelopeJson = json, EnvelopeSha256 = WebsiteDraftWrite.Hash(json) };
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationCertificateStage.Create(f.Actor, f.Lease, f.Policy, f.Plan, delivery, TimeProvider.System));
    }

    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    internal sealed class Fixture : IDisposable
    {
        internal TerminalActor Actor { get; } = new("owner", null, [], BffSessionValidation.Binding(new('a', 64)), "stage-test", null);
        internal WebsiteCertificateMaterial Material { get; } = WebsiteCertificateMaterial.CreateSelfSigned(["one.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        internal WebsiteCertificateDeliveryCipher Cipher { get; } = new(new byte[32]);
        internal WebsitePublicationPlan Plan { get; }
        internal WebsitePublicationDelivery Delivery { get; }
        internal WebsitePublicationLease Lease { get; }
        internal WebsitePublicationPolicy Policy { get; }
        internal Fixture()
        {
            var now = DateTimeOffset.UtcNow; var site = Guid.NewGuid(); var listeners = new SiteListener[] { new("127.0.0.1", 18443) };
            var runtime = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), listeners);
            var binding = WebsiteRuntimeBinding.Create("site-host", "sites", new('a', 64), runtime.TopologySha256, listeners);
            Policy = new(binding, []);
            var certificate = StaticSiteTlsConfiguration.Create(StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(site, listeners, ["one.example"])], [])),
                [new(site, listeners, Guid.NewGuid(), 1, Material)], now).Bindings.Single().Certificate;
            var draft = new WebsiteDraftSnapshot(site, "网站", "sites", new(site, listeners, ["one.example"]), 1, 1, "Draft", now, now,
                new(certificate.Id, certificate.Version, certificate.PublicSha256, listeners));
            var target = new WebsitePublicationSite[] { new(Guid.NewGuid(), draft) };
            var command = WebsitePublicationCommand.Create(Actor, Guid.NewGuid(), site, 1, 0, 0, "Publish", binding);
            var token = Guid.NewGuid(); var text = WebsitePublicationData.Serialize(target);
            var intent = new WebsitePublicationIntent { Id = command.Id, SiteId = site, DraftRevisionId = target[0].DraftRevisionId,
                IdempotencyKey = command.IdempotencyKey, ActorSubject = Actor.Subject, LoginBinding = Actor.LoginBinding!, TraceId = Actor.TraceId,
                Action = "Publish", RequestSha256 = command.RequestSha256, HostResourceId = binding.HostResourceId, ContentRootId = binding.ContentRootId,
                RuntimeInstanceId = binding.InstanceId, TopologySha256 = binding.TopologySha256, PreviousGeneration = WebsitePublicationData.Bootstrap,
                TargetGeneration = WebsitePublicationData.ApprovalPlan(target, listeners, []).Generation,
                AllocationJson = JsonSerializer.Serialize(listeners, WebsitePublicationData.Json), BeforeJson = "[]", BeforeSha256 = WebsiteDraftWrite.Hash("[]"),
                TargetJson = text, TargetSha256 = WebsiteDraftWrite.Hash(text), State = "Executing", LeaseToken = token,
                CreatedAtUtc = now.AddSeconds(-5), RootStartedAtUtc = now.AddSeconds(-4), LeaseExpiresAtUtc = now.AddMinutes(1) };
            Lease = new(intent, token, 1); var json = WebsitePublicationApproval.From(command, intent).Serialize();
            Plan = new() { Id = command.Id, SiteId = site, IdempotencyKey = command.IdempotencyKey, ActorSubject = Actor.Subject,
                LoginBinding = Actor.LoginBinding!, RequestSha256 = command.RequestSha256, PlanJson = json, PlanSha256 = WebsiteDraftWrite.Hash(json),
                CreatedAtUtc = now.AddMinutes(-1), ExpiresAtUtc = now.AddMinutes(4), State = "Registered", SettledAtUtc = now.AddSeconds(-5) };
            Delivery = WebsitePublicationDeliveryData.Create(Plan, Cipher.Seal(WebsitePublicationDeliveryData.Binding(Plan), Material, TimeProvider.System));
        }
        internal WebsitePublicationCertificateStage Create() => WebsitePublicationCertificateStage.Create(Actor, Lease, Policy, Plan, Delivery, TimeProvider.System);
        public void Dispose() { Material.Dispose(); Cipher.Dispose(); }
    }
    private static void Reject(Action action) => Assert.True(Record.Exception(action) is ArgumentException or InvalidOperationException);
}
