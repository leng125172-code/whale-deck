using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class WebsitePublicationRpcBindingTests
{
    [Fact]
    public void HomepageChecksRequireTheirOwnCapabilityAndBoundedPublishedIndexes()
    {
        var caps = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsiteHomepageBinding.ProtocolMinor };
        caps.Capabilities.Add(WebsitePublicationBinding.Capability);
        Assert.False(WebsiteHomepageBinding.IsSupported(caps));
        caps.Capabilities.Add(WebsiteHomepageBinding.Capability);
        Assert.True(WebsiteHomepageBinding.IsSupported(caps));
        caps.ProtocolMinor--;
        Assert.False(WebsiteHomepageBinding.IsSupported(caps));
        var query = new WebsiteHomepageQuery
        {
            Scope = new()
            {
                SchemaVersion = 1, SiteId = Guid.NewGuid().ToString("N"), ActorSubject = "owner", LoginBinding = new('A', 64),
                RuntimeInstanceId = new('b', 64), TopologySha256 = new('c', 64)
            },
            PublishedVersion = 1, SitesJson = "[{}]", SitesSha256 = new('a', 64), Generation = new('d', 64),
            HostnameIndex = 31, ListenerIndex = 15
        };
        Assert.True(WebsiteHomepageBinding.IsValid(query));
        var modified = query.Clone();
        modified.ListenerIndex = 16;
        Assert.False(WebsiteHomepageBinding.IsValid(modified));
        modified = query.Clone();
        modified.HostnameIndex = 32;
        Assert.False(WebsiteHomepageBinding.IsValid(modified));
        var unknown = WebsiteHomepageQuery.Parser.ParseFrom(query.ToByteArray().Concat(new byte[] { 64, 1 }).ToArray());
        Assert.False(WebsiteHomepageBinding.IsValid(unknown));
        var path = Path.GetTempFileName();
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            File.WriteAllBytes(path, key);
            var validator = new CapabilityValidator(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = path }).Build());
            var method = WebsiteHomepageBinding.Method;
            var token = Token(key, query, method, 45);
            modified = query.Clone();
            modified.ListenerIndex = 0;
            Assert.False(validator.ValidateWebsiteHomepage(token, method, modified));
            Assert.False(validator.ValidateWebsiteHomepage(token, WebsiteTrafficBinding.Method, query));
            Assert.True(validator.ValidateWebsiteHomepage(token, method, query));
            Assert.False(validator.ValidateWebsiteHomepage(token, method, query));
        }
        finally { File.Delete(path); CryptographicOperations.ZeroMemory(key); }
    }

    [Fact]
    public void TrafficNeedsThePublishedSiteCapabilityAndCanonicalIdentifiers()
    {
        var caps = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsiteTrafficBinding.ProtocolMinor };
        caps.Capabilities.Add(WebsitePublicationBinding.Capability);
        Assert.False(WebsiteTrafficBinding.IsSupported(caps));
        caps.Capabilities.Add(WebsiteTrafficBinding.Capability);
        Assert.True(WebsiteTrafficBinding.IsSupported(caps));
        caps.ProtocolMinor--;
        Assert.False(WebsiteTrafficBinding.IsSupported(caps));
        var query = new WebsiteTrafficQuery
        {
            SchemaVersion = 1, SiteId = Guid.NewGuid().ToString("N"), ActorSubject = "owner", LoginBinding = new('A', 64),
            RuntimeInstanceId = new('b', 64), TopologySha256 = new('c', 64)
        };
        Assert.True(WebsiteTrafficBinding.IsValid(query));
        Action<WebsiteTrafficQuery>[] changes = [
            q => q.SchemaVersion++, q => q.ActorSubject = " ", q => q.LoginBinding = new('a', 64),
            q => q.RuntimeInstanceId = "other", q => q.TopologySha256 = "", q => q.SiteId = Guid.Empty.ToString("N")];
        foreach (var change in changes)
        {
            var other = query.Clone();
            change(other);
            Assert.False(WebsiteTrafficBinding.IsValid(other));
        }
    }

    [Fact]
    public void BodyCapabilityBindsOwnerSessionLeaseRevisionsVersionsManifestsAndMethodAndIsSingleUse()
    {
        var path = Path.GetTempFileName(); var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            File.WriteAllBytes(path, key);
            var validator = new CapabilityValidator(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = path }).Build());
            var request = Request(); var token = Token(key, request, WebsitePublicationBinding.Apply, 45);
            Assert.False(validator.Validate(token, WebsitePublicationBinding.Apply));
            Assert.False(validator.Validate(token, WebsitePublicationBinding.Service + "GetCapabilities"));
            Assert.False(validator.ValidateWebsitePublication(token, WebsitePublicationBinding.Inspect, request));
            Action<WebsitePublicationRequest>[] changes = [
                r => r.ActorSubject = "other", r => r.LoginBinding = new('B', 64), r => r.LeaseToken = Guid.NewGuid().ToString("N"),
                r => r.OperationId = Guid.NewGuid().ToString("N"), r => r.IdempotencyKey = Guid.NewGuid().ToString("N"),
                r => r.SiteId = Guid.NewGuid().ToString("N"), r => r.DraftRevisionId = Guid.NewGuid().ToString("N"),
                r => r.Action = "Unpublish", r => r.DraftVersion++, r => r.ExpectedPublishedVersion++, r => r.ExpectedHostVersion++,
                r => r.HostResourceId = "other.host", r => r.ContentRootId = "other.root", r => r.RuntimeInstanceId = new('b', 64),
                r => r.TopologySha256 = new('b', 64), r => r.PreviousGeneration = new('b', 64), r => r.TargetGeneration = new('b', 64),
                r => r.RequestSha256 = new('b', 64), r => r.BeforeJson += " ", r => r.BeforeSha256 = new('b', 64),
                r => r.TargetJson += " ", r => r.TargetSha256 = new('b', 64) ];
            foreach (var change in changes)
            {
                var other = request.Clone(); change(other); Assert.True(WebsitePublicationBinding.IsValid(other));
                Assert.False(validator.ValidateWebsitePublication(token, WebsitePublicationBinding.Apply, other));
            }
            Assert.True(validator.ValidateWebsitePublication(token, WebsitePublicationBinding.Apply, request));
            Assert.False(validator.ValidateWebsitePublication(token, WebsitePublicationBinding.Apply, request));
            Assert.False(validator.ValidateWebsitePublication(Token(key, request, WebsitePublicationBinding.Apply, -1), WebsitePublicationBinding.Apply, request));
            Assert.False(validator.ValidateWebsitePublication(Token(key, request, WebsitePublicationBinding.Apply, 120), WebsitePublicationBinding.Apply, request));
            Assert.False(validator.ValidateWebsitePublication(Token(key, request, WebsitePublicationBinding.Apply, 45), WebsitePublicationBinding.Service + "Other", request));
        }
        finally { File.Delete(path); CryptographicOperations.ZeroMemory(key); }
    }

    [Fact]
    public void WireBudgetsCountUtf8AndRejectPathsUnsupportedSchemasAndNoncanonicalIds()
    {
        var request = Request(); Assert.True(WebsitePublicationBinding.IsValid(request));
        request.TargetJson = new('界', WebsitePublicationBinding.MaximumManifestBytes / 3 + 1);
        Assert.False(WebsitePublicationBinding.IsValid(request));
        request = Request(); request.HostResourceId = "/etc/other"; Assert.False(WebsitePublicationBinding.IsValid(request));
        request = Request(); request.SchemaVersion = 2; Assert.False(WebsitePublicationBinding.IsValid(request));
        request = Request(); request.OperationId = Guid.ParseExact(request.OperationId, "N").ToString("D");
        Assert.False(WebsitePublicationBinding.IsValid(request));
        request = Request(); request.LoginBinding = new('a', 64); Assert.False(WebsitePublicationBinding.IsValid(request));
        request = Request(); request.DraftVersion = long.MaxValue; Assert.False(WebsitePublicationBinding.IsValid(request));
    }

    [Fact]
    public async Task UnregisteredAgentDoesNotAdvertiseWebsiteCapabilityOrItsProtocolVersion()
    {
        var caps = await new AgentGrpcService(null!).GetCapabilities(new(), null!);
        Assert.DoesNotContain(WebsitePublicationBinding.Capability, caps.Capabilities);
        Assert.False(WebsitePublicationBinding.IsSupported(caps));
        caps.ProtocolMinor = WebsitePublicationBinding.ProtocolMinor; Assert.False(WebsitePublicationBinding.IsSupported(caps));
        caps.Capabilities.Add(WebsitePublicationBinding.Capability); Assert.True(WebsitePublicationBinding.IsSupported(caps));
        caps.ProtocolMajor = 2; Assert.False(WebsitePublicationBinding.IsSupported(caps));
    }

    [Fact]
    public void BindingQueryHasAnExactSchemaBodyAndSeparateSingleUseMethodCapability()
    {
        var query = new WebsitePublicationBindingQuery { SchemaVersion = 1 };
        Assert.True(WebsitePublicationBinding.IsValid(query));
        var unknown = WebsitePublicationBindingQuery.Parser.ParseFrom(query.ToByteArray().Concat(new byte[] { 16, 1 }).ToArray());
        Assert.False(WebsitePublicationBinding.IsValid(unknown));
        var path = Path.GetTempFileName(); var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            File.WriteAllBytes(path, key);
            var validator = new CapabilityValidator(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = path }).Build());
            var token = Token(key, query, WebsitePublicationBinding.GetBinding, 45);
            Assert.False(validator.Validate(token, WebsitePublicationBinding.GetBinding));
            Assert.False(validator.ValidateWebsitePublicationBinding(token, WebsitePublicationBinding.Apply, query));
            Assert.False(validator.ValidateWebsitePublicationBinding(token, WebsitePublicationBinding.GetBinding, unknown));
            Assert.True(validator.ValidateWebsitePublicationBinding(token, WebsitePublicationBinding.GetBinding, query));
            Assert.False(validator.ValidateWebsitePublicationBinding(token, WebsitePublicationBinding.GetBinding, query));
            Assert.False(validator.ValidateWebsitePublication(Token(key, Request(), WebsitePublicationBinding.GetBinding, 45), WebsitePublicationBinding.GetBinding, Request()));
        }
        finally { File.Delete(path); CryptographicOperations.ZeroMemory(key); }
    }

    [Fact]
    public void Http01RequiresExplicitAgentSupportAndBindsEachLeaseOperation()
    {
        var caps = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsiteTlsPublicationBinding.ProtocolMinor };
        caps.Capabilities.AddRange([WebsitePublicationBinding.Capability, WebsiteCertificateStageBinding.Capability,
            WebsiteTlsPublicationBinding.Capability]);
        Assert.False(WebsiteHttp01Binding.IsSupported(caps));
        caps.ProtocolMinor = WebsiteHttp01Binding.ProtocolMinor;
        Assert.False(WebsiteHttp01Binding.IsSupported(caps));
        caps.Capabilities.Add(WebsiteHttp01Binding.Capability);
        Assert.True(WebsiteHttp01Binding.IsSupported(caps));
        var token = new string('T', 43);
        var request = new WebsiteHttp01Request
        {
            SchemaVersion = 1, Action = "Open", LeaseId = Guid.NewGuid().ToString("N"),
            Start = new() { OrderId = Guid.NewGuid().ToString("N"), SiteId = Guid.NewGuid().ToString("N"),
                ActorSubject = "test-user", LoginBinding = new('A', 64), PublishedVersion = 2, RuntimeInstanceId = new('b', 64),
                Generation = new('c', 64), SitesSha256 = new('d', 64), SitesJson = "[{}]", Hostname = "site.example.test",
                Token = token, KeyAuthorization = token + "." + new string('X', 43) }
        };
        Assert.True(WebsiteHttp01Binding.IsValid(request));
        var path = Path.GetTempFileName();
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            File.WriteAllBytes(path, key);
            var validator = new CapabilityValidator(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = path }).Build());
            var method = WebsiteHttp01Binding.Method;
            var signature = Token(key, request, method, 45);
            Assert.False(validator.Validate(signature, method));
            Assert.False(validator.ValidateWebsiteHttp01(signature, WebsitePublicationBinding.Apply, request));
            var changed = request.Clone();
            changed.Start.PublishedVersion++;
            Assert.False(validator.ValidateWebsiteHttp01(signature, method, changed));
            changed.Start = request.Start.Clone();
            changed.Start.Hostname = "other.example.test";
            Assert.False(validator.ValidateWebsiteHttp01(signature, method, changed));
            Assert.True(validator.ValidateWebsiteHttp01(signature, method, request));
            Assert.False(validator.ValidateWebsiteHttp01(signature, method, request));
            var refresh = new WebsiteHttp01Request { SchemaVersion = 1, Action = "Refresh",
                LeaseId = request.LeaseId, OpenSha256 = WebsitePublicationBinding.Hash(request) };
            var renewal = Token(key, refresh, method, 45);
            var close = refresh.Clone();
            close.Action = "Close";
            Assert.False(validator.ValidateWebsiteHttp01(renewal, method, close));
            Assert.True(validator.ValidateWebsiteHttp01(renewal, method, refresh));
            close.Start = request.Start;
            Assert.False(WebsiteHttp01Binding.IsValid(close));
            changed.Start.Token += "/";
            Assert.False(WebsiteHttp01Binding.IsValid(changed));
        }
        finally { File.Delete(path); CryptographicOperations.ZeroMemory(key); }
    }

    private static WebsitePublicationRequest Request() => new()
    {
        SchemaVersion = 1, OperationId = Guid.NewGuid().ToString("N"), IdempotencyKey = Guid.NewGuid().ToString("N"),
        SiteId = Guid.NewGuid().ToString("N"), DraftRevisionId = Guid.NewGuid().ToString("N"), LeaseToken = Guid.NewGuid().ToString("N"),
        ActorSubject = "synthetic-owner", LoginBinding = new('A', 64), Action = "Publish", DraftVersion = 1,
        HostResourceId = "whaledeck.sites", ContentRootId = "whaledeck.files.sites", RuntimeInstanceId = new('a', 64),
        TopologySha256 = new('a', 64), PreviousGeneration = new('0', 64), TargetGeneration = new('a', 64), RequestSha256 = new('a', 64),
        BeforeJson = "[]", BeforeSha256 = new('a', 64), TargetJson = "[]", TargetSha256 = new('a', 64)
    };
    private static string Token(byte[] key, IMessage request, string method, int lifetime)
    {
        var expires = DateTimeOffset.UtcNow.AddSeconds(lifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        return expires + "." + nonce + "." + Convert.ToHexString(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes(WebsitePublicationBinding.Payload(expires, nonce, method, WebsitePublicationBinding.Hash(request)))));
    }
}
