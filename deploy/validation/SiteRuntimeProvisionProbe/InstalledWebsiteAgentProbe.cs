using System.Net.Sockets;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

[SupportedOSPlatform("linux")]
internal static class InstalledWebsiteAgentProbe
{
    internal static async Task RunAsync(string[] args)
    {
        var mode = args[0]; var lab = args[1]; var socket = args[2]; var key = args[3];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Agent:SocketPath"] = socket, ["Agent:CapabilityKeyFile"] = key }).Build();
        var gateway = new AgentGateway(configuration);
        var handler = new SocketsHttpHandler { UseProxy = false, ConnectCallback = async (_, ct) =>
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); return new NetworkStream(connection, ownsSocket: true); }
            catch { connection.Dispose(); throw; }
        } };
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        var client = new AgentService.AgentServiceClient(channel);
        var expected = mode != "installed-unavailable";
        CapabilitiesResponse? capabilities = null;
        while (capabilities is null)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                var response = await client.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: timeout.Token);
                if (response.Capabilities.Contains(WebsitePublicationBinding.Capability) == expected) capabilities = response;
            }
            catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { }
            if (capabilities is null) await Task.Delay(100, timeout.Token);
        }
        var health = await client.GetHealthAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: timeout.Token);
        Require(health.Healthy && health.DockerAvailable && capabilities.Capabilities.Contains("host.read"), "other Agent services remain available");
        if (!expected)
        {
            var refused = false;
            try { _ = await gateway.GetWebsitePublicationPolicyAsync(timeout.Token); }
            catch (RpcException error) when (error.StatusCode is StatusCode.Unimplemented or StatusCode.Unavailable or StatusCode.FailedPrecondition) { refused = true; }
            Require(refused, "unavailable website capability refuses production policy requests");
            var rawClient = new WebsitePublicationService.WebsitePublicationServiceClient(channel);
            var query = new WebsitePublicationBindingQuery { SchemaVersion = 1 };
            await Refuse(() => rawClient.GetBindingAsync(query, Headers(query, WebsitePublicationBinding.GetBinding),
                deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: timeout.Token).ResponseAsync);
            var saved = WebsitePublicationRequest.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(lab, "dispatch.pb")));
            await Refuse(() => rawClient.InspectAsync(saved, Headers(saved, WebsitePublicationBinding.Inspect),
                deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: timeout.Token).ResponseAsync);
            Console.WriteLine(JsonSerializer.Serialize(new { mode, actualProductionAgentHealth = true, websiteCapability = false,
                policyRefused = true, directBindingRpcRefused = true, directInspectRpcRefused = true }));
            return;

            Metadata Headers(IMessage request, string method)
            {
                var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var nonce = Guid.NewGuid().ToString("N");
                var payload = WebsitePublicationBinding.Payload(expires, nonce, method, WebsitePublicationBinding.Hash(request));
                var signature = Convert.ToHexString(HMACSHA256.HashData(File.ReadAllBytes(key), Encoding.UTF8.GetBytes(payload)));
                return new() { { "x-whaledeck-capability", expires + "." + nonce + "." + signature } };
            }
            static async Task Refuse(Func<Task> action)
            {
                try { await action(); }
                catch (RpcException error) when (error.StatusCode is StatusCode.Unimplemented or StatusCode.Unavailable or StatusCode.FailedPrecondition) { return; }
                throw new InvalidOperationException("Unavailable installed policy did not refuse a valid direct RPC.");
            }
        }
        Require(capabilities.ProtocolMinor >= WebsitePublicationBinding.ProtocolMinor, "actual production protocol capability");
        var policy = await gateway.GetWebsitePublicationPolicyAsync(timeout.Token);
        Require(policy.Runtime.HostResourceId == "whaledeck.sites" && policy.Runtime.Allocation.Count == 1, "installed runtime binding");
        var listener = policy.Runtime.Allocation.Single();
        var previous = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), policy.Runtime.Allocation);
        var target = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([
            new(Guid.Parse("11111111-1111-4111-8111-111111111111"), [listener], ["installed.example"], false)
        ], policy.ProtectedListeners), policy.Runtime.Allocation);
        var bindingPath = Path.Combine(lab, "client-binding.json");
        var first = mode == "installed-apply";
        var binding = first ? new ClientBinding(Guid.NewGuid(), Guid.NewGuid(), policy.Runtime.InstanceId, policy.Runtime.TopologySha256) :
            JsonSerializer.Deserialize<ClientBinding>(File.ReadAllText(bindingPath)) ?? throw new InvalidOperationException();
        Require(binding.RuntimeId == policy.Runtime.InstanceId && binding.Topology == policy.Runtime.TopologySha256, "same runtime after independent Agent restart");
        var dispatch = ProvisionProbe.Dispatch(previous, target, policy.Runtime, 1, binding.Key, binding.Lease);
        WebsitePublicationReceipt receipt;
        if (first)
        {
            File.WriteAllText(bindingPath, JsonSerializer.Serialize(binding));
            receipt = await gateway.ApplyAsync(dispatch, timeout.Token);
            Require(receipt.Outcome == "Applied", "actual production private publication");
            File.WriteAllBytes(Path.Combine(lab, "dispatch.pb"), WebsitePublicationWire.Request(dispatch).ToByteArray());
            File.WriteAllText(Path.Combine(lab, "client-receipt.json"), JsonSerializer.Serialize(receipt));
        }
        else
        {
            var observation = await gateway.InspectAsync(dispatch, timeout.Token);
            Require(observation.State == "Settled" && !observation.HasUnresolvedIntent && observation.Receipt is not null, "production read-only receipt");
            receipt = observation.Receipt!;
            Require(receipt == JsonSerializer.Deserialize<WebsitePublicationReceipt>(File.ReadAllText(Path.Combine(lab, "client-receipt.json"))), "permanent receipt is identical after independent restart");
        }
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder("http", listener.Address, listener.Port, "/").Uri);
        request.Headers.Host = "installed.example";
        using var responseHttp = await http.SendAsync(request, timeout.Token);
        Require((int)responseHttp.StatusCode == 200 && await responseHttp.Content.ReadAsStringAsync(timeout.Token) == "actual-production-agent-site\n" &&
            responseHttp.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == target.Generation, "actual host HTTP matches generation");
        Console.WriteLine(JsonSerializer.Serialize(new { mode, actualProductionAgentHealth = true, websiteCapability = true,
            runtimeId = policy.Runtime.InstanceId, topology = policy.Runtime.TopologySha256, receipt, actualHostHttp = 200, applyCalled = first }));
    }
    private sealed record ClientBinding(Guid Key, Guid Lease, string RuntimeId, string Topology);
    private static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("Installed production Agent check failed: " + name); }
}
