using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Infrastructure.Agent;
using Rpc = WhaleDeck.Contracts.Agent.V1;

[SupportedOSPlatform("linux")]
internal sealed class RegisteredWebsiteRpcProbe : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly GrpcChannel _channel;
    private readonly byte[] _key;
    private readonly string _keyFile;
    private readonly string _socket;
    private readonly FaultControl _faults;
    internal AgentGateway Gateway { get; }
    internal Rpc.WebsitePublicationService.WebsitePublicationServiceClient Client { get; }
    private RegisteredWebsiteRpcProbe(WebApplication app, GrpcChannel channel, byte[] key, string keyFile, string socket, AgentGateway gateway, FaultControl faults)
    { _app = app; _channel = channel; _key = key; _keyFile = keyFile; _socket = socket; Gateway = gateway; Client = new(channel); _faults = faults; }
    internal int CapabilityCalls => Volatile.Read(ref _faults.CapabilityCalls);
    internal int BindingCalls => Volatile.Read(ref _faults.BindingCalls);
    internal void DelayNextCapabilities() => Interlocked.Exchange(ref _faults.DelayCapabilities, 1);
    internal void OmitNextRedirect() => Interlocked.Exchange(ref _faults.OmitRedirect, 1);
    internal void OmitNextTransferLimits() => Interlocked.Exchange(ref _faults.OmitTransferLimits, 1);
    internal void OmitNextTlsCapability() => Interlocked.Exchange(ref _faults.OmitTls, 1);
    internal int ApplyCalls => Volatile.Read(ref _faults.ApplyCalls);
    internal string SocketPath => _socket;
    internal string CapabilityKeyFile => _keyFile;
    internal Task AbortedResponse => _faults.Aborted.Task;
    internal int StageCalls => Volatile.Read(ref _faults.StageCalls);
    internal void AbortNextApplyReply()
    { _faults.Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously); Interlocked.Exchange(ref _faults.AbortNextApply, 1); }

    internal static async Task<RegisteredWebsiteRpcProbe> OpenAsync(WebsitePublicationRpcHost host, string lab, string user,
        string suffix, bool denyPeer = false, Func<Rpc.WebsitePublicationApplyReply, Task>? holdReply = null)
    {
        var key = RandomNumberGenerator.GetBytes(32); var keyFile = Path.Combine(lab, "rpc-" + suffix + ".key");
        using (var file = new FileStream(keyFile, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite })) file.Write(key);
        var socket = Path.Combine(lab, "s" + suffix);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
        builder.Logging.ClearProviders(); builder.Configuration["Agent:CapabilityKeyFile"] = keyFile;
        var gid = uint.Parse(user.Split(':')[1], CultureInfo.InvariantCulture);
        builder.Configuration["Agent:AllowedPeerGid"] = checked(gid + (denyPeer ? 1U : 0U)).ToString(CultureInfo.InvariantCulture);
        builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
        var faults = new FaultControl();
        builder.Services.AddGrpc(options =>
        {
            options.Interceptors.Add<CapabilityInterceptor>(); options.Interceptors.Add<AgentErrorInterceptor>();
            options.Interceptors.Add<HoldReply>();
        }).AddServiceOptions<WebsitePublicationGrpcService>(options =>
        { options.MaxReceiveMessageSize = WebsiteCertificateStageBinding.MaximumRequestBytes; options.MaxSendMessageSize = WebsitePublicationBinding.MaximumReplyBytes; });
        builder.Services.AddSingleton(host); builder.Services.AddSingleton<IWebsitePublicationHostResolver>(host);
        builder.Services.AddSingleton<CapabilityValidator>(); builder.Services.AddSingleton<PeerCredentialPolicy>();
        builder.Services.AddSingleton(new AgentGrpcService(null!, host));
        builder.Services.AddSingleton(new HoldReply(faults, holdReply));
        var app = builder.Build(); app.UseMiddleware<PeerCredentialGuard>();
        app.MapGrpcService<AgentGrpcService>(); app.MapGrpcService<WebsitePublicationGrpcService>();
        await app.StartAsync(); File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Agent:SocketPath"] = socket, ["Agent:CapabilityKeyFile"] = keyFile }).Build();
        var handler = new SocketsHttpHandler { UseProxy = false, ConnectCallback = async (_, ct) =>
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try { await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct); return new NetworkStream(connection, ownsSocket: true); }
            catch { connection.Dispose(); throw; }
        } };
        return new(app, GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler }), key, keyFile, socket, new(configuration), faults);
    }

    internal async Task<string[]> CheckGuardsAsync(WebsitePublicationDispatch dispatch)
    {
        var failures = new List<string>(); var request = WebsitePublicationWire.Request(dispatch);
        await Reject("missing-token", () => Client.InspectAsync(request).ResponseAsync, StatusCode.PermissionDenied);
        await Reject("legacy-method-token", () => Client.InspectAsync(request, Headers(request, WebsitePublicationBinding.Inspect, legacy: true)).ResponseAsync, StatusCode.PermissionDenied);
        await Reject("wrong-method", () => Client.ApplyAsync(request, Headers(request, WebsitePublicationBinding.Inspect)).ResponseAsync, StatusCode.PermissionDenied);
        var token = Headers(request, WebsitePublicationBinding.Inspect);
        var changed = request.Clone(); changed.TargetJson += " ";
        await Reject("changed-body", () => Client.InspectAsync(changed, token).ResponseAsync, StatusCode.PermissionDenied);
        changed = request.Clone(); changed.ActorSubject = "other-synthetic-owner";
        await Reject("changed-owner", () => Client.InspectAsync(changed, token).ResponseAsync, StatusCode.PermissionDenied);
        var duplicated = Headers(request, WebsitePublicationBinding.Inspect); duplicated.Add(duplicated[0]);
        await Reject("duplicate-token", () => Client.InspectAsync(request, duplicated).ResponseAsync, StatusCode.PermissionDenied);
        var replayed = Headers(request, WebsitePublicationBinding.Inspect);
        var observed = await Client.InspectAsync(request, replayed);
        if (observed.State != "Settled") throw new InvalidOperationException("Expected settled receipt over private UDS");
        await Reject("single-use-nonce", () => Client.InspectAsync(request, replayed).ResponseAsync, StatusCode.PermissionDenied);
        changed = request.Clone(); changed.LeaseToken = Guid.NewGuid().ToString("N");
        await Reject("permanent-lease-binding", () => Client.InspectAsync(changed, Headers(changed, WebsitePublicationBinding.Inspect)).ResponseAsync, StatusCode.FailedPrecondition);
        changed = request.Clone();
        var sites = WebsitePublicationData.Read(changed.TargetJson, changed.TargetSha256);
        var selected = sites.Single(site => site.Draft.SiteId == dispatch.SiteId);
        var replacement = selected with { Draft = selected.Draft with { DisplayName = "Changed reviewed metadata with identical routing" } };
        changed.TargetJson = WebsitePublicationData.Serialize(sites.Select(site => site == selected ? replacement : site).ToArray());
        changed.TargetSha256 = WebsiteDraftWrite.Hash(changed.TargetJson);
        await Reject("permanent-reviewed-body-binding", () => Client.ApplyAsync(changed, Headers(changed, WebsitePublicationBinding.Apply)).ResponseAsync, StatusCode.FailedPrecondition);
        changed = request.Clone(); changed.RequestSha256 = new('c', 64);
        await Reject("recomputed-command-hash", () => Client.InspectAsync(changed, Headers(changed, WebsitePublicationBinding.Inspect)).ResponseAsync, StatusCode.InvalidArgument);
        changed = request.Clone(); changed.TargetJson = new('x', WebsitePublicationBinding.MaximumManifestBytes + 1);
        await Reject("manifest-byte-budget", () => Client.InspectAsync(changed, Headers(changed, WebsitePublicationBinding.Inspect)).ResponseAsync, StatusCode.PermissionDenied);
        return failures.ToArray();

        async Task Reject(string name, Func<Task> action, StatusCode expected)
        {
            try { await action(); }
            catch (RpcException error) when (error.StatusCode == expected) { failures.Add(name); return; }
            throw new InvalidOperationException("Expected private RPC refusal " + name);
        }
    }

    private Metadata Headers(Google.Protobuf.IMessage request, string method, bool legacy = false)
    {
        var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var payload = legacy ? expires + "." + nonce + "." + method : WebsitePublicationBinding.Payload(expires, nonce, method, WebsitePublicationBinding.Hash(request));
        var signature = Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload)));
        return new() { { "x-whaledeck-capability", expires + "." + nonce + "." + signature } };
    }

    internal async Task<int> CheckCertificateGuardsAsync(WebsitePublicationCertificateStage stage)
    {
        var request = WebsitePublicationWire.CertificateStage(stage); var refused = 0;
        async Task Reject(Rpc.WebsiteCertificateStageRequest body, Metadata headers)
        {
            try { await Client.StageCertificateAsync(body, headers); }
            catch (RpcException error) when (error.StatusCode is StatusCode.PermissionDenied or StatusCode.FailedPrecondition or StatusCode.InvalidArgument)
            { refused++; return; }
            throw new InvalidOperationException("Expected certificate stage refusal.");
        }
        await Reject(request, Headers(request, WebsiteCertificateStageBinding.Method, legacy: true));
        await Reject(request, Headers(request, WebsitePublicationBinding.Inspect));
        var changed = request.Clone(); changed.DeliverySha256 = new('a', 64);
        await Reject(changed, Headers(request, WebsiteCertificateStageBinding.Method));
        var duplicates = Headers(request, WebsiteCertificateStageBinding.Method); duplicates.Add(duplicates[0]);
        await Reject(request, duplicates);
        var reused = Headers(request, WebsiteCertificateStageBinding.Method);
        _ = await Client.StageCertificateAsync(request, reused);
        await Reject(request, reused);
        changed = request.Clone(); changed.Publication.RuntimeInstanceId = new('b', 64);
        await Reject(changed, Headers(changed, WebsiteCertificateStageBinding.Method));
        changed = request.Clone(); changed.LeaseExpiresAtUtcTicks = DateTimeOffset.UtcNow.AddSeconds(-1).UtcTicks;
        await Reject(changed, Headers(changed, WebsiteCertificateStageBinding.Method));
        changed = request.Clone();
        var envelope = System.Text.Json.Nodes.JsonNode.Parse(changed.DeliveryJson)!.AsObject();
        envelope["binding"]!["owner"] = "different-owner";
        changed.DeliveryJson = envelope.ToJsonString(WebsitePublicationData.Json);
        changed.DeliverySha256 = WebsiteDraftWrite.Hash(changed.DeliveryJson);
        await Reject(changed, Headers(changed, WebsiteCertificateStageBinding.Method));
        return refused;
    }

    internal async Task RequirePeerDeniedAsync(WebsitePublicationDispatch dispatch)
    {
        try { await Gateway.InspectAsync(dispatch, default); }
        catch (RpcException error) when (error.StatusCode == StatusCode.PermissionDenied) { return; }
        throw new InvalidOperationException("Actual kernel peer credentials were not rejected");
    }

    public async ValueTask DisposeAsync()
    {
        Gateway.Dispose(); _channel.Dispose(); await _app.StopAsync(); await _app.DisposeAsync();
        CryptographicOperations.ZeroMemory(_key); File.Delete(_keyFile); File.Delete(_socket);
    }

    private sealed class FaultControl
    {
        internal int CapabilityCalls;
        internal int BindingCalls;
        internal int DelayCapabilities;
        internal int OmitTls;
        internal int OmitRedirect;
        internal int OmitTransferLimits;
        internal int AbortNextApply;
        internal int ApplyCalls;
        internal int StageCalls;
        internal TaskCompletionSource Aborted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class HoldReply(FaultControl faults, Func<Rpc.WebsitePublicationApplyReply, Task>? hold) : Interceptor
    {
        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context,
            UnaryServerMethod<TRequest, TResponse> continuation)
        {
            if (context.Method == WebsitePublicationBinding.Apply) Interlocked.Increment(ref faults.ApplyCalls);
            if (context.Method == WebsiteCertificateStageBinding.Method) Interlocked.Increment(ref faults.StageCalls);
            if (context.Method == WebsitePublicationBinding.GetBinding) Interlocked.Increment(ref faults.BindingCalls);
            var reply = await continuation(request, context);
            if (reply is Rpc.CapabilitiesResponse capabilities)
            {
                Interlocked.Increment(ref faults.CapabilityCalls);
                if (Interlocked.Exchange(ref faults.DelayCapabilities, 0) == 1)
                    await Task.Delay(5200, context.CancellationToken);
                if (Interlocked.Exchange(ref faults.OmitRedirect, 0) == 1)
                    capabilities.Capabilities.Remove(WebsitePublicationBinding.HttpsRedirectCapability);
                if (Interlocked.Exchange(ref faults.OmitTransferLimits, 0) == 1)
                    capabilities.Capabilities.Remove(WebsitePublicationBinding.TransferLimitsCapability);
                if (Interlocked.Exchange(ref faults.OmitTls, 0) == 1)
                    capabilities.Capabilities.Remove(WebsiteTlsPublicationBinding.Capability);
            }
            if (context.Method == WebsitePublicationBinding.Apply && reply is Rpc.WebsitePublicationApplyReply publication)
            {
                if (Interlocked.Exchange(ref faults.AbortNextApply, 0) == 1)
                {
                    context.GetHttpContext().Abort(); faults.Aborted.TrySetResult();
                }
                if (hold is not null) await hold(publication);
            }
            return reply;
        }
    }
}
