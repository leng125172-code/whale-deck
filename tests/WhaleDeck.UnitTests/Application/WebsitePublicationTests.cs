using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsitePublicationTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly TerminalActor Actor = new("owner", null, [], BffSessionValidation.Binding(new string('a', 64)), "trace-one", null);

    [Fact]
    public void ABindingCopiesAndCanonicalizesTheTrustedAllocationAndPreservesExistingGeneration()
    {
        var inputs = new[] { new SiteListener("127.0.0.2", 18080), new SiteListener("127.0.0.1", 18080) };
        var configuration = StaticSiteConfiguration.Create([new(Site, inputs, ["one.example"])], []);
        var original = StaticSiteRuntimePlan.Create(configuration);
        var binding = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), original.TopologySha256, inputs);
        inputs[0] = new("0.0.0.0", 9999);
        Assert.Equal("127.0.0.1", binding.Allocation[0].Address);
        Assert.Equal(original.Generation, StaticSiteRuntimePlan.CreateAllocated(configuration, binding.Allocation).Generation);
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)binding.Allocation)[0] = inputs[0]);
        Assert.Throws<ArgumentException>(() => WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), new('0', 64), binding.Allocation));
    }

    [Fact]
    public void RequestsBindSessionVersionActionAndRuntimeButNotRetryTrace()
    {
        var runtime = Binding(); var key = Guid.NewGuid();
        var first = WebsitePublicationCommand.Create(Actor, key, Site, 1, 0, 0, "Publish", runtime);
        var retry = WebsitePublicationCommand.Create(Actor with { TraceId = "trace-two" }, key, Site, 1, 0, 0, "Publish", runtime);
        Assert.Equal(first.Id, retry.Id); Assert.Equal(first.RequestSha256, retry.RequestSha256);
        var other = WebsitePublicationCommand.Create(Actor with { LoginBinding = BffSessionValidation.Binding(new string('b', 64)) }, key, Site, 1, 0, 0, "Publish", runtime);
        Assert.NotEqual(first.Id, other.Id); Assert.NotEqual(first.RequestSha256, other.RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsitePublicationCommand.Create(Actor, key, Site, 2, 0, 0, "Publish", runtime).RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsitePublicationCommand.Create(Actor, key, Site, 1, 1, 1, "Unpublish", runtime).RequestSha256);
        Assert.Throws<ArgumentException>(() => WebsitePublicationCommand.Create(Actor with { LoginBinding = Actor.LoginBinding.ToLowerInvariant() }, key, Site, 1, 0, 0, "Publish", runtime));
    }

    [Theory]
    [InlineData("../root")]
    [InlineData("/data/sites")]
    [InlineData("Root")]
    [InlineData("root\n")]
    public void RuntimeRootsAreOpaqueRegisteredIdsAndNotFilesystemPaths(string value) =>
        Assert.Throws<ArgumentException>(() => WebsiteRuntimeBinding.Create("whaledeck.sites", value, new('f', 64), Binding().TopologySha256, Binding().Allocation));

    [Fact]
    public void FrozenManifestsRoundTripAndCannotSilentlyChangeHistoryOrPublishATombstone()
    {
        var snapshot = Snapshot("one.example");
        var original = WebsitePublicationData.Serialize([new(Guid.NewGuid(), snapshot)]);
        var restored = WebsitePublicationData.Read(original, WebsiteDraftWrite.Hash(original));
        Assert.Equal(Site, Assert.Single(restored).Draft.SiteId);
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.Read(original.Replace("one.example", "other.example", StringComparison.Ordinal), WebsiteDraftWrite.Hash(original)));
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.Serialize([new(Guid.NewGuid(), snapshot with { State = "DeletedDraft" })]));
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.Serialize([new(Guid.NewGuid(), snapshot), new(Guid.NewGuid(), snapshot)]));
        Assert.True(WebsitePublicationData.Json.IsReadOnly);
    }

    [Fact]
    public void ReservationsKeepOtherPublishedOwnersButAllowTheSameSiteToEditItsOwnDraft()
    {
        var live = new WebsitePublicationSite(Guid.NewGuid(), Snapshot("one.example"));
        WebsitePublicationData.Reservations(live.Draft.Routing, [live], []);
        Assert.Throws<ArgumentException>(() => WebsitePublicationData.Reservations(
            live.Draft.Routing with { Id = Guid.NewGuid() }, [live], []));
    }

    private static WebsiteRuntimeBinding Binding()
    {
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([Snapshot("one.example").Routing], []));
        return WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), plan.TopologySha256,
            plan.Bindings.Select(binding => binding.Host).ToArray());
    }
    private static WebsiteDraftSnapshot Snapshot(string name) => new(Site, "说明站点", "whaledeck.files.sites",
        StaticSiteConfiguration.Create([new(Site, [new("127.0.0.1", 18080)], [name])], []).Sites[0], 1, 1, "Draft",
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
}
