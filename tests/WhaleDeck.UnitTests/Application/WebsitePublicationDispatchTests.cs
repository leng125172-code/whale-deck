using System.Text.Json;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsitePublicationDispatchTests
{
    private static readonly TerminalActor Actor = new("publisher", null, [], BffSessionValidation.Binding(new string('a', 64)), "dispatch-test", null);
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Fact]
    public void DispatchFreezesCommittedIntentAndDoesNotRetainMutableLeaseState()
    {
        var (lease, policy) = Fixture();
        var dispatch = WebsitePublicationDispatch.Create(Actor, lease, policy);
        lease.Intent.State = "Cancelled"; lease.Intent.LeaseToken = Guid.NewGuid();
        Assert.Equal(lease.Token, dispatch.LeaseToken);
        Assert.Equal(Site, Assert.Single(dispatch.Plan.HostConfiguration.Sites).Id);
        Assert.Equal(dispatch.TargetGeneration, dispatch.Plan.Generation);
        Assert.Equal(lease.Intent.TargetJson, dispatch.TargetJson);
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)dispatch.Runtime.Allocation).Clear());
    }

    [Theory]
    [InlineData("state", "Queued")]
    [InlineData("leaseToken", "22222222-2222-4222-8222-222222222222")]
    [InlineData("actorSubject", "other-owner")]
    [InlineData("hostResourceId", "other.host")]
    [InlineData("contentRootId", "other.root")]
    [InlineData("runtimeInstanceId", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee")]
    [InlineData("action", "Unpublish")]
    [InlineData("previousGeneration", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee")]
    [InlineData("targetGeneration", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee")]
    [InlineData("requestSha256", "not-a-digest")]
    public void DispatchRefusesForeignOrChangedCommittedBindings(string field, string value)
    {
        var (lease, policy) = Fixture();
        var json = JsonSerializer.SerializeToNode(lease.Intent, WebsitePublicationData.Json)!.AsObject(); json[field] = value;
        var changed = json.Deserialize<WebsitePublicationIntent>(WebsitePublicationData.Json)!;
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor, new(changed, lease.Token), policy));
    }

    [Fact]
    public void ValidlyHashedManifestCannotAlsoChangeAnUnreviewedPeerSite()
    {
        var (lease, policy) = Fixture();
        var target = WebsitePublicationData.Read(lease.Intent.TargetJson, lease.Intent.TargetSha256);
        var peer = target[0].Draft with { SiteId = Guid.NewGuid(), Routing = target[0].Draft.Routing with
            { Id = Guid.NewGuid(), Hostnames = new[] { "peer.example" } } };
        peer = peer with { Routing = peer.Routing with { Id = peer.SiteId } };
        var expanded = target.Append(new WebsitePublicationSite(Guid.NewGuid(), peer)).ToArray();
        var json = JsonSerializer.SerializeToNode(lease.Intent, WebsitePublicationData.Json)!.AsObject();
        var text = WebsitePublicationData.Serialize(expanded);
        json["targetJson"] = text; json["targetSha256"] = WebsiteDraftWrite.Hash(text);
        json["targetGeneration"] = WebsitePublicationData.Plan(expanded, policy.Runtime.Allocation, []).Generation;
        var changed = json.Deserialize<WebsitePublicationIntent>(WebsitePublicationData.Json)!;
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor, new(changed, lease.Token), policy));
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor, lease, new(policy.Runtime, policy.Runtime.Allocation)));
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor with { LoginBinding = new('B', 64) }, lease, policy));
    }

    [Fact]
    public void ReceiptMustBindEveryOperationRuntimeTopologyAndGenerationField()
    {
        var (lease, policy) = Fixture(); var dispatch = WebsitePublicationDispatch.Create(Actor, lease, policy);
        var receipt = new WebsitePublicationReceipt(dispatch.OperationId, dispatch.Runtime.InstanceId, dispatch.PreviousGeneration,
            dispatch.TargetGeneration, dispatch.Runtime.TopologySha256, "Applied");
        dispatch.RequireReceipt(receipt); dispatch.RequireReceipt(receipt with { Outcome = "Restored" });
        foreach (var changed in new[] { receipt with { OperationId = Guid.NewGuid() }, receipt with { RuntimeInstanceId = new('e', 64) },
            receipt with { PreviousGeneration = new('e', 64) }, receipt with { TargetGeneration = new('e', 64) },
            receipt with { TopologySha256 = new('e', 64) }, receipt with { Outcome = "Unregistered" } })
            Assert.Throws<ArgumentException>(() => dispatch.RequireReceipt(changed));
    }

    [Fact]
    public void UnpublishRetainsTheApprovedCurrentDraftVersionIndependentlyOfThePublishedRevision()
    {
        var (lease, policy) = Fixture(); var row = lease.Intent;
        var command = WebsitePublicationCommand.Create(Actor, row.IdempotencyKey, row.SiteId, 5, 1, 1, "Unpublish", policy.Runtime);
        var json = JsonSerializer.SerializeToNode(row, WebsitePublicationData.Json)!.AsObject();
        json["id"] = command.Id; json["requestSha256"] = command.RequestSha256; json["action"] = "Unpublish";
        json["expectedHostVersion"] = 1; json["expectedPublishedVersion"] = 1;
        json["beforeJson"] = row.TargetJson; json["beforeSha256"] = row.TargetSha256; json["previousGeneration"] = row.TargetGeneration;
        json["targetJson"] = "[]"; json["targetSha256"] = WebsiteDraftWrite.Hash("[]");
        json["targetGeneration"] = WebsitePublicationData.Plan([], policy.Runtime.Allocation, []).Generation;
        var unpublish = json.Deserialize<WebsitePublicationIntent>(WebsitePublicationData.Json)!;
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor, new(unpublish, lease.Token), policy));
        var dispatch = WebsitePublicationDispatch.Create(Actor, new(unpublish, lease.Token, 5), policy);
        Assert.Equal(5, dispatch.DraftVersion); Assert.Empty(dispatch.Plan.HostConfiguration.Sites);
        Assert.Throws<ArgumentException>(() => WebsitePublicationDispatch.Create(Actor, new(unpublish, lease.Token, 4), policy));
    }

    [Fact]
    public void FullRuntimeAllocationRemainsBoundedAndProtectedEvenWhenSocketsHaveNoPublishedSites()
    {
        var listeners = Enumerable.Range(0, 128).Select(index => new SiteListener("127.0.0.1", 18000 + index)).ToArray();
        var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), listeners);
        var runtime = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), plan.TopologySha256, listeners);
        Assert.Equal(128, new WebsitePublicationPolicy(runtime, []).Runtime.Allocation.Count);
        Assert.Throws<ArgumentException>(() => new WebsitePublicationPolicy(runtime, [listeners[^1]]));
    }

    private static (WebsitePublicationLease Lease, WebsitePublicationPolicy Policy) Fixture()
    {
        var site = new WebsitePublicationSite(Guid.NewGuid(), new(Site, "发布夹具", "whaledeck.files.sites",
            new(Site, [new("127.0.0.1", 18080)], ["one.example"]), 1, 1, "Draft", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([site.Draft.Routing], []));
        var runtime = WebsiteRuntimeBinding.Create("whaledeck.sites", site.Draft.ContentRootId, new('f', 64), plan.TopologySha256,
            plan.Bindings.Select(binding => binding.Host).ToArray());
        var text = WebsitePublicationData.Serialize([site]); var key = Guid.NewGuid();
        var command = WebsitePublicationCommand.Create(Actor, key, Site, 1, 0, 0, "Publish", runtime);
        var token = Guid.NewGuid();
        var intent = new WebsitePublicationIntent
        {
            Id = command.Id, SiteId = Site, DraftRevisionId = site.DraftRevisionId, IdempotencyKey = key,
            ActorSubject = Actor.Subject, LoginBinding = Actor.LoginBinding, TraceId = Actor.TraceId, Action = "Publish",
            RequestSha256 = command.RequestSha256, HostResourceId = runtime.HostResourceId, ContentRootId = runtime.ContentRootId,
            RuntimeInstanceId = runtime.InstanceId, TopologySha256 = runtime.TopologySha256,
            PreviousGeneration = WebsitePublicationData.Bootstrap, TargetGeneration = plan.Generation,
            AllocationJson = JsonSerializer.Serialize(runtime.Allocation, WebsitePublicationData.Json),
            BeforeJson = "[]", BeforeSha256 = WebsiteDraftWrite.Hash("[]"), TargetJson = text, TargetSha256 = WebsiteDraftWrite.Hash(text),
            State = "Executing", LeaseToken = token, RootStartedAtUtc = DateTimeOffset.UnixEpoch, CreatedAtUtc = DateTimeOffset.UnixEpoch
        };
        return (new(intent, token), new(runtime, []));
    }
}
