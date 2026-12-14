using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteTlsApprovalPlanTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Certificate = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly SiteListener Http = new("127.0.0.1", 18080), Https = new("127.0.0.1", 18443);
    private static readonly TerminalActor Actor = new("owner", null, [], BffSessionValidation.Binding(new string('a', 64)), "tls-approval", null);
    private static readonly SiteListener[] Allocation = [Http, Https];

    [Fact]
    public void PublicReferencesProduceTheExactMaterialValidatedConfigurationAndGeneration()
    {
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["one.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        var snapshot = Draft();
        var runtime = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([snapshot.Routing], []), Allocation);
        var full = StaticSiteTlsConfiguration.Create(runtime, [new(Site, [Https], Certificate, 1, material)], DateTimeOffset.UtcNow);
        var revision = Assert.Single(full.Bindings).Certificate;
        var reference = new WebsiteDraftTlsSnapshot(Certificate, 1, revision.PublicSha256, [Https]);
        var compiled = WebsitePublicationData.ApprovalPlan([new(Guid.NewGuid(), snapshot with { Tls = reference })], Allocation, []);
        Assert.Equal(full.Generation, compiled.Generation); Assert.Equal(full.Include, compiled.Include);
        Assert.Equal(runtime.TopologySha256, compiled.TopologySha256); Assert.Equal(runtime.Bindings, compiled.Bindings);
        Assert.DoesNotContain("BEGIN", JsonSerializer.Serialize(compiled), StringComparison.Ordinal);
        Assert.Contains(revision.Directory, compiled.Include, StringComparison.Ordinal);
        Assert.Null(runtime.TlsReferences);
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(compiled, [], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void HttpAndEmptyReferencesKeepTheOriginalGenerationIncludeAndJsonShape()
    {
        var snapshot = Draft(); var sites = new[] { new WebsitePublicationSite(Guid.NewGuid(), snapshot) };
        var runtime = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([snapshot.Routing], []), Allocation);
        var compiled = WebsitePublicationData.ApprovalPlan(sites, Allocation, []);
        Assert.Equal(runtime.Generation, compiled.Generation); Assert.Equal(runtime.Include, compiled.Include);
        Assert.Equal(JsonSerializer.Serialize(runtime), JsonSerializer.Serialize(compiled));
        Assert.DoesNotContain("TlsReferences", JsonSerializer.Serialize(compiled), StringComparison.Ordinal);
        Assert.Equal(runtime.Generation, compiled.WithTlsReferences([]).Generation);
        Assert.Equal(runtime.Include, WebsitePublicationData.Plan(sites, Allocation, []).Include);
    }

    [Fact]
    public void CertificateRevisionAndPublicDigestAreBoundToTheGeneration()
    {
        var snapshot = Draft() with { Tls = Selection() };
        StaticSiteRuntimePlan Compile(WebsiteDraftTlsSnapshot tls) => WebsitePublicationData.ApprovalPlan(
            [new(Guid.NewGuid(), snapshot with { Tls = tls })], Allocation, []);
        var first = Compile(snapshot.Tls!);
        foreach (var value in new[] { snapshot.Tls! with { CertificateVersion = 2 }, snapshot.Tls! with { PublicSha256 = new string('c', 64) },
                     snapshot.Tls! with { CertificateId = Guid.NewGuid() }, snapshot.Tls! with { Listeners = [Http] } })
        {
            var changed = Compile(value); Assert.NotEqual(first.Generation, changed.Generation);
            Assert.Equal(first.TopologySha256, changed.TopologySha256);
        }
        Assert.Equal("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE", Assert.Throws<InvalidOperationException>(() =>
            WebsitePublicationData.Plan([new(Guid.NewGuid(), snapshot)], Allocation, [])).Message);
    }

    [Fact]
    public void ReferencesAreFrozenCanonicalAndCannotMixProtocolsOnASharedSocket()
    {
        var list = new[] { new SiteListener("127.0.0.1", 18443) };
        var input = new[] { new SiteTlsReferenceBinding(Site, Selection() with { Listeners = list }) };
        var runtime = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([Draft().Routing], []), Allocation);
        var plan = runtime.WithTlsReferences(input); var generation = plan.Generation;
        list[0] = Http; input[0] = new(Guid.NewGuid(), Selection());
        Assert.Equal(Https, Assert.Single(Assert.Single(plan.TlsReferences!).Selection.Listeners));
        Assert.Equal(generation, plan.Generation);
        Assert.Throws<NotSupportedException>(() => ((IList<SiteTlsReferenceBinding>)plan.TlsReferences!).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)plan.TlsReferences![0].Selection.Listeners).Clear());
        var peer = Draft() with { SiteId = Guid.NewGuid() };
        peer = peer with { Routing = peer.Routing with { Id = peer.SiteId, Hostnames = ["other.example"] } };
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.ApprovalPlan(
            [new(Guid.NewGuid(), Draft() with { Tls = Selection() }), new(Guid.NewGuid(), peer)], Allocation, []));
        Assert.Throws<ArgumentException>(() => runtime.WithTlsReferences([new(Site, Selection()), new(Site, Selection())]));
        Assert.Throws<ArgumentException>(() => runtime.WithTlsReferences([new(Guid.NewGuid(), Selection())]));
        Assert.Throws<ArgumentException>(() => runtime.WithTlsReferences([new(Site, Selection() with { PublicSha256 = "injected;" })]));
    }

    [Fact]
    public void TwoSitesCannotBindDifferentMaterialToTheSameCertificateRevision()
    {
        var peer = Draft() with { SiteId = Guid.NewGuid() };
        peer = peer with { Routing = peer.Routing with { Id = peer.SiteId, Hostnames = ["other.example"] }, Tls = Selection() with { PublicSha256 = new string('d', 64) } };
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.ApprovalPlan(
            [new(Guid.NewGuid(), Draft() with { Tls = Selection() }), new(Guid.NewGuid(), peer)], Allocation, []));
    }

    [Fact]
    public void ApprovalStoresTheFixedSelectionAndAuthenticatesItsCanonicalBytes()
    {
        var (command, intent) = Intent(Selection());
        var approval = WebsitePublicationApproval.From(command, intent);
        Assert.Equal(Selection().PublicSha256, approval.Tls!.PublicSha256);
        Assert.Equal(1, approval.Tls.CertificateVersion);
        var json = approval.Serialize(); var row = Row(command, json);
        var read = WebsitePublicationApproval.Read(row);
        Assert.Equal(json, read.Serialize());
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)read.Tls!.Listeners).Clear());
        var changed = approval with { Tls = approval.Tls! with { CertificateVersion = 2 } };
        Assert.NotEqual(WebsiteDraftWrite.Hash(json), WebsiteDraftWrite.Hash(changed.Serialize()));
        Assert.Throws<ArgumentException>(() => WebsitePublicationApproval.Read(Row(command, json, new string('0', 64))));
    }

    [Fact]
    public void HttpApprovalKeepsEveryOriginalPropertyAndOmitsTheNewOptionalField()
    {
        var (command, intent) = Intent(null); var a = WebsitePublicationApproval.From(command, intent);
        var legacy = JsonSerializer.Serialize(new { a.Id, a.SiteId, a.Key, a.ActorSubject, a.LoginBinding,
            a.DraftVersion, a.PublishedVersion, a.HostVersion, a.Action, a.HostResourceId, a.ContentRootId,
            a.InstanceId, a.TopologySha256, a.Allocation, a.RevisionId, a.PreviousGeneration, a.TargetGeneration,
            a.BeforeSha256, a.TargetSha256 }, WebsitePublicationData.Json);
        Assert.Equal(legacy, a.Serialize()); Assert.Null(WebsitePublicationApproval.Read(Row(command, legacy)).Tls);
    }

    private static WebsiteDraftSnapshot Draft()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Site, "website", "sites", new(Site, Allocation, ["one.example"]), 1, 1, "Draft", now, now);
    }
    private static WebsiteDraftTlsSnapshot Selection() => new(Certificate, 1, new string('b', 64), [Https]);
    private static (WebsitePublicationCommand Command, WebsitePublicationIntent Intent) Intent(WebsiteDraftTlsSnapshot? tls)
    {
        var target = new[] { new WebsitePublicationSite(Guid.NewGuid(), Draft() with { Tls = tls }) };
        var plan = WebsitePublicationData.ApprovalPlan(target, Allocation, []);
        var runtime = WebsiteRuntimeBinding.Create("site-runtime", "sites", new string('a', 64), plan.TopologySha256, Allocation);
        var command = WebsitePublicationCommand.Create(Actor, Guid.NewGuid(), Site, 1, 0, 0, "Publish", runtime);
        var before = WebsitePublicationData.Serialize([]); var json = WebsitePublicationData.Serialize(target);
        var intent = new WebsitePublicationIntent { Id = command.Id, SiteId = Site, ActorSubject = Actor.Subject, LoginBinding = Actor.LoginBinding,
            TraceId = Actor.TraceId, DraftRevisionId = target[0].DraftRevisionId, IdempotencyKey = command.IdempotencyKey,
            Action = command.Action, RequestSha256 = command.RequestSha256, HostResourceId = runtime.HostResourceId, ContentRootId = "sites",
            RuntimeInstanceId = runtime.InstanceId, TopologySha256 = runtime.TopologySha256, AllocationJson = JsonSerializer.Serialize(Allocation, WebsitePublicationData.Json),
            PreviousGeneration = WebsitePublicationData.Bootstrap, TargetGeneration = plan.Generation, BeforeJson = before,
            BeforeSha256 = WebsiteDraftWrite.Hash(before), TargetJson = json, TargetSha256 = WebsiteDraftWrite.Hash(json), CreatedAtUtc = DateTimeOffset.UtcNow };
        return (command, intent);
    }
    private static WebsitePublicationPlan Row(WebsitePublicationCommand command, string json, string? digest = null) => new()
    {
        Id = command.Id, SiteId = command.SiteId, IdempotencyKey = command.IdempotencyKey, ActorSubject = Actor.Subject,
        LoginBinding = Actor.LoginBinding, RequestSha256 = command.RequestSha256, PlanJson = json,
        PlanSha256 = digest ?? WebsiteDraftWrite.Hash(json), CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5)
    };
}
