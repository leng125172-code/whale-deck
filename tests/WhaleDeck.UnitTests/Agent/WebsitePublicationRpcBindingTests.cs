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
