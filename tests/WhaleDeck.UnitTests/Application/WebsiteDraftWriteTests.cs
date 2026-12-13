using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Application.Services;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteDraftWriteTests
{
    private static readonly Guid SiteId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Key = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static TerminalActor Actor => new("owner", null, [], new string('a', 64), "trace-1", null);
    private static StaticSiteDefinition Routing => new(SiteId, [new("0.0.0.0", 18080)], ["example.com"]);

    [Fact]
    public void ActualBffBindingIsAcceptedWithoutChangingItsCase()
    {
        var binding = BffSessionValidation.Binding(new string('c', 64));
        Assert.True(BffSessionValidation.ValidBinding(binding));
        Assert.NotEqual(binding.ToLowerInvariant(), binding);
        var command = WebsiteDraftWrite.Create(Actor with { LoginBinding = binding }, Key, "Create", 0,
            "实际BFF会话草稿", "whaledeck.files.sites", Routing);
        Assert.Equal(binding, command.LoginBinding);
    }

    [Theory]
    [InlineData("", "whaledeck.files.sites")]
    [InlineData(" name", "whaledeck.files.sites")]
    [InlineData("name\n", "whaledeck.files.sites")]
    [InlineData("name", "")]
    [InlineData("name", "../sites")]
    [InlineData("name", "/data/sites")]
    [InlineData("name", "sites\n")]
    [InlineData("name", "$root")]
    [InlineData("name", "Sites")]
    public void DisplayNameAndRegisteredRootReferenceCannotBeRawPathsOrControlText(string name, string root) =>
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.Create(Actor, Key, "Create", 0, name, root, Routing));

    [Theory]
    [InlineData("Publish", 0)]
    [InlineData("Create", 1)]
    [InlineData("Replace", 0)]
    [InlineData("DeleteDraft", 0)]
    [InlineData("Replace", -1)]
    [InlineData("Replace", long.MaxValue)]
    public void UnpublishedDraftCommandsDoNotBecomePublishCommandsOrLoseVersionFences(string action, long version) =>
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.Create(Actor, Key, action, version, "站点", "whaledeck.files.sites", Routing));

    [Fact]
    public void IdentityAndSessionInputsAreBoundedAndMustExist()
    {
        foreach (var actor in new[] { Actor with { Subject = "" }, Actor with { Subject = " owner" },
                     Actor with { Subject = new string('a', 257) }, Actor with { LoginBinding = "session" },
                     Actor with { LoginBinding = new string('G', 64) }, Actor with { TraceId = "trace\0" } })
            Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.Create(actor, Key, "Create", 0, "站点", "whaledeck.files.sites", Routing));
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.Create(Actor, Guid.Empty, "Create", 0, "站点", "whaledeck.files.sites", Routing));
    }

    [Fact]
    public void NormalizedRequestHashIgnoresInputOrderingAndRetryTraceButBindsTheOwnerLoginAndMutation()
    {
        var definition = new StaticSiteDefinition(SiteId, [new("::1", 18081), new("127.0.0.1", 18080)], ["B.example.", "A.EXAMPLE"]);
        var first = WebsiteDraftWrite.Create(Actor, Key, "Create", 0, "站点", "whaledeck.files.sites", definition);
        var reordered = definition with { Listeners = definition.Listeners.Reverse().ToArray(), Hostnames = ["a.example", "b.example"] };
        var retry = WebsiteDraftWrite.Create(Actor with { TraceId = "retry-trace" }, Key, "Create", 0, "站点", "whaledeck.files.sites", reordered);
        Assert.Equal(first.RequestSha256, retry.RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor with { Subject = "peer" }, Key, "Create", 0, "站点", "whaledeck.files.sites", definition).RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor with { LoginBinding = new string('b', 64) }, Key, "Create", 0, "站点", "whaledeck.files.sites", definition).RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor, Key, "Create", 0, "改名", "whaledeck.files.sites", definition).RequestSha256);
        Assert.NotEqual(first.RequestSha256, WebsiteDraftWrite.Create(Actor, Key, "Replace", 1, "站点", "whaledeck.files.sites", definition).RequestSha256);
    }

    [Fact]
    public void CallerCannotChangeTheValidatedRouteAfterComputingItsRequestHash()
    {
        var names = new[] { "EXAMPLE.com" };
        var listeners = new[] { new SiteListener("127.0.0.1", 18080) };
        var write = WebsiteDraftWrite.Create(Actor, Key, "Create", 0, "站点", "whaledeck.files.sites", new(SiteId, listeners, names));
        var hash = write.RequestSha256;
        names[0] = "changed.example"; listeners[0] = new("0.0.0.0", 80);
        Assert.Equal("example.com", Assert.Single(write.Routing.Hostnames));
        Assert.Equal("127.0.0.1", Assert.Single(write.Routing.Listeners).Address);
        Assert.Equal(hash, write.RequestSha256);
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)write.Routing.Listeners)[0] = new("0.0.0.0", 80));
    }

    [Fact]
    public void BindingCaseIsOpaqueAndNotNormalizedForLegacyReplays()
    {
        var lower = WebsiteDraftWrite.Create(Actor, Key, "Create", 0, "站点", "whaledeck.files.sites", Routing);
        var upper = WebsiteDraftWrite.Create(Actor with { LoginBinding = Actor.LoginBinding.ToUpperInvariant() }, Key,
            "Create", 0, "站点", "whaledeck.files.sites", Routing);
        Assert.NotEqual(lower.RequestSha256, upper.RequestSha256);
        Assert.Equal(new string('a', 64), lower.LoginBinding);
        Assert.Equal(new string('A', 64), upper.LoginBinding);
    }

    [Fact]
    public void StoredReplaySnapshotsMustAuthenticateTheirExactBytesAndRemainUnpublished()
    {
        var now = DateTimeOffset.Parse("2026-12-13T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var snapshot = new WebsiteDraftSnapshot(SiteId, "站点", "whaledeck.files.sites", Routing, 1, 1, "Draft", now, now);
        var text = WebsiteDraftWrite.SerializeSnapshot(snapshot);
        var restored = WebsiteDraftWrite.ReadSnapshot(text, WebsiteDraftWrite.Hash(text));
        Assert.Equal(snapshot.SiteId, restored.SiteId); Assert.Equal("Draft", restored.State);
        Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(text + " ", WebsiteDraftWrite.Hash(text)));
        foreach (var invalid in new[] { snapshot with { State = "Published" }, snapshot with { Version = 0 },
                     snapshot with { ContentRootId = "../sites" }, snapshot with { Routing = Routing with { Id = Guid.NewGuid() } },
                     snapshot with { UpdatedAtUtc = now.AddSeconds(-1) } })
        {
            var bad = WebsiteDraftWrite.SerializeSnapshot(invalid);
            Assert.Throws<ArgumentException>(() => WebsiteDraftWrite.ReadSnapshot(bad, WebsiteDraftWrite.Hash(bad)));
        }
    }
}
