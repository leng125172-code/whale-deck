using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Agent;

public sealed partial class DevelopmentArchiveRpcTests
{
    private static WorkspaceRestoreObservationRequest RestoreRequest() => new()
    {
        TaskId = "11111111-2222-4333-8444-555555555555", RequestSha256 = new string('b', 64), Verification = Request(2)
    };

    [Fact]
    public void RestoreCommandsRequireExactActionAndReceipt()
    {
        var reference = RestoreRequest();
        var command = new WorkspaceRestoreCommand { TaskId = reference.TaskId, Verification = reference.Verification };
        var digest = DevelopmentRestoreBinding.SubmissionHash(reference);
        foreach (var method in new[] { DevelopmentRestoreBinding.Submit, DevelopmentRestoreBinding.Run, DevelopmentRestoreBinding.Recover,
            DevelopmentRestoreBinding.Cancel, DevelopmentRestoreBinding.Cleanup, DevelopmentRestoreBinding.Release })
        {
            command.RequestSha256 = method == DevelopmentRestoreBinding.Submit ? "" : reference.RequestSha256;
            Assert.True(DevelopmentRestoreBinding.IsCommand(method, command));
            using var input = JsonDocument.Parse(DevelopmentRestoreBinding.CommandInput(method, command));
            Assert.Equal(method != DevelopmentRestoreBinding.Submit, input.RootElement.TryGetProperty("requestSha256", out _));
            Assert.Equal(digest, Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
                input.RootElement.GetProperty("submission").GetRawText()))));
            var action = DevelopmentRestoreBinding.ActionName(method);
            var json = JsonSerializer.Serialize(new { taskId = command.TaskId, requestSha256 = reference.RequestSha256,
                submissionSha256 = digest, action });
            Assert.Equal(action, DevelopmentRestoreBinding.ParseCommand(method, command, json).Action);
            foreach (var invalid in new[] { json.Replace(action, "observe"), json.Replace(digest, new string('a', 64)),
                json.Replace(command.TaskId, reference.Verification.TaskId), json.Replace(reference.RequestSha256, "bad"),
                json.Replace("{", "{\"action\":\"invalid\",") })
                Assert.Throws<FormatException>(() => DevelopmentRestoreBinding.ParseCommand(method, command, invalid));
            command.RequestSha256 = method == DevelopmentRestoreBinding.Submit ? reference.RequestSha256 : "";
            Assert.False(DevelopmentRestoreBinding.IsCommand(method, command));
        }
        Assert.False(DevelopmentRestoreBinding.IsCommand(DevelopmentRestoreBinding.Observe, command));
    }

    [Fact]
    public void RestoreSubmissionMatchesPythonAndRejectsUnboundOrAmbiguousReplies()
    {
        var request = RestoreRequest();
        Assert.True(DevelopmentRestoreBinding.IsValid(request));
        const string expected = "4596b3ea8da79f393bea8e4332ce6b1c60b360bd77a201ea7dad3caaff49a265";
        Assert.Equal(expected, DevelopmentRestoreBinding.SubmissionHash(request));
        var input = DevelopmentRestoreBinding.HostInput(request);
        Assert.DoesNotContain("owner", input);
        Assert.DoesNotContain("trace", input);
        var other = request.Clone();
        other.Verification.Storage.ActorSubject = "second";
        Assert.Equal(input, DevelopmentRestoreBinding.HostInput(other));
        Assert.NotEqual(DevelopmentRestoreBinding.Hash(request), DevelopmentRestoreBinding.Hash(other));
        foreach (var state in new[] { "Pending", "Running", "Interrupted", "Succeeded", "Cleaning", "Cancelled", "Cleaned" })
        {
            var json = JsonSerializer.Serialize(new { taskId = request.TaskId, requestSha256 = request.RequestSha256,
                submissionSha256 = expected, status = state });
            Assert.Equal(state, DevelopmentRestoreBinding.Parse(request, json).Status);
            foreach (var invalid in new[] { json.Replace(state, "Unknown"), json.Replace(expected, new string('0', 64)),
                json.Replace(request.TaskId, request.Verification.TaskId), json.Replace(request.RequestSha256, expected),
                json[..^1] + ",\"status\":\"Cleaned\"}", json[..^1] + ",\"path\":null}", json.PadRight(513) })
                Assert.Throws<FormatException>(() => DevelopmentRestoreBinding.Parse(request, invalid));
        }
        foreach (var change in new Action<WorkspaceRestoreObservationRequest>[]
        {
            r => r.Verification = Request(0), r => r.Verification = Request(1),
            r => r.TaskId = r.Verification.ArchiveId, r => r.TaskId = r.Verification.TaskId,
            r => r.TaskId = "../other", r => r.RequestSha256 = new string('B', 64),
            r => r.Verification.Storage.TraceId = new string('z', 5000)
        })
        {
            var invalid = request.Clone();
            change(invalid);
            Assert.False(DevelopmentRestoreBinding.IsValid(invalid));
        }
    }

    [Fact]
    public async Task RestoreObservationRequiresCapabilityAndChecksSignedUnixRequestAndReply()
    {
        var directory = Directory.CreateTempSubdirectory("wd-restore-rpc-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var key = RandomNumberGenerator.GetBytes(32);
            var keyFile = Path.Combine(directory.FullName, "key"); await File.WriteAllBytesAsync(keyFile, key, timeout.Token);
            var socket = Path.Combine(directory.FullName, "agent.sock");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders(); builder.Configuration["Agent:CapabilityKeyFile"] = keyFile;
            builder.WebHost.ConfigureKestrel(o => o.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc(o => o.Interceptors.Add<CapabilityInterceptor>());
            builder.Services.AddSingleton<CapabilityValidator>(); builder.Services.AddSingleton<RestoreCapabilities>();
            builder.Services.AddSingleton<RestoreReceiver>();
            await using var server = builder.Build(); server.MapGrpcService<RestoreCapabilities>(); server.MapGrpcService<RestoreReceiver>();
            await server.StartAsync(timeout.Token);
            using var gateway = new AgentGateway(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Agent:CapabilityKeyFile"] = keyFile, ["Agent:SocketPath"] = socket }).Build());
            var actor = new TerminalActor("administrator", null, [], new string('a', 64), "trace", null);
            var original = Request(2);
            var workspace = new WorkspaceDefinition(Guid.Parse(original.Storage.WorkspaceId), "qa", "old-owner", "nvme-main",
                WorkspaceStorageAllocation.Allocated, 3, new(100, 128, 256), new(1, []), new string('a', 64), DateTimeOffset.UtcNow)
                { LifecycleState = "Stopped", LifecycleVersion = 2 };
            var receiver = server.Services.GetRequiredService<RestoreReceiver>();
            var caps = server.Services.GetRequiredService<RestoreCapabilities>();
            var task = new WorkspaceArchiveTask(Guid.Parse(original.TaskId), Guid.Parse(original.ArchiveId),
                "verify", 2, original.PlanSha256, original.ReceiptSha256);
            var restore = new WorkspaceRestoreReference(Guid.Parse(RestoreRequest().TaskId), task, RestoreRequest().RequestSha256);
            Task<WorkspaceRestoreState> Observe() => gateway.ObserveRestoreAsync(actor, workspace, restore, timeout.Token);
            Assert.Equal(WorkspaceArchiveFailure.Unsupported, (await Assert.ThrowsAsync<WorkspaceArchiveException>(Observe)).Failure);
            Assert.Equal(0, receiver.Calls);
            caps.Enabled = true;
            Assert.Equal("Cleaning", (await Observe()).Status);
            Assert.Equal(1, receiver.Calls);
            await Assert.ThrowsAsync<ArgumentException>(() => gateway.ObserveRestoreAsync(actor,
                workspace with { LifecycleState = "Active" }, restore, timeout.Token));
            var signed = receiver.LastToken!;
            using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler
            {
                UseProxy = false, ConnectCallback = async (_, token) =>
                {
                    var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), token); return new NetworkStream(connection, ownsSocket: true);
                }
            } });
            var client = new DevelopmentRestoreService.DevelopmentRestoreServiceClient(channel);
            var request = RestoreRequest();
            request.Verification.Storage.ActorSubject = actor.Subject;
            Metadata Sign()
            {
                var expiry = DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var nonce = Guid.NewGuid().ToString("N");
                var payload = DevelopmentRestoreBinding.Payload(expiry, nonce, DevelopmentRestoreBinding.Observe, DevelopmentRestoreBinding.Hash(request));
                return new() { { "x-whaledeck-capability", $"{expiry}.{nonce}.{Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload)))}" } };
            }
            async Task Denied(WorkspaceRestoreObservationRequest body, Metadata headers)
            {
                var error = await Assert.ThrowsAsync<RpcException>(async () => await client.ObserveAsync(body, headers, cancellationToken: timeout.Token));
                Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
            }
            await Denied(request, new());
            await Denied(request, new() { { "x-whaledeck-capability", signed } });
            var duplicate = Sign();
            duplicate.Add("x-whaledeck-capability", duplicate[0].Value);
            await Denied(request, duplicate);
            foreach (var change in new Action<WorkspaceRestoreObservationRequest>[]
            {
                r => r.TaskId = Guid.NewGuid().ToString("D"), r => r.RequestSha256 = new string('c', 64),
                r => r.Verification.ExpectedEpoch += 2, r => r.Verification.Storage.ActorSubject = "peer",
                r => r.Verification.Storage.TraceId = "other", r => r.Verification.ArchiveId = Guid.NewGuid().ToString("D")
            })
            {
                var changed = request.Clone();
                change(changed);
                await Denied(changed, Sign());
            }
            var body = new WorkspaceRestoreCommand { TaskId = request.TaskId, Verification = request.Verification,
                RequestSha256 = request.RequestSha256 };
            Metadata SignCommand(string method)
            {
                var expiry = DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                var nonce = Guid.NewGuid().ToString("N");
                var payload = DevelopmentRestoreBinding.CommandPayload(expiry, nonce, method, DevelopmentRestoreBinding.CommandHash(body));
                return new() { { "x-whaledeck-capability", $"{expiry}.{nonce}.{Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload)))}" } };
            }
            var changedBody = body.Clone();
            changedBody.Verification.Storage.ActorSubject = "other";
            foreach (var (input, headers) in new[] { (body, Sign()), (body, SignCommand(DevelopmentRestoreBinding.Recover)),
                (changedBody, SignCommand(DevelopmentRestoreBinding.Run)) })
            {
                var denied = await Assert.ThrowsAsync<RpcException>(async () => await client.RunAsync(input, headers, cancellationToken: timeout.Token));
                Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
            }
            var signedRun = SignCommand(DevelopmentRestoreBinding.Run);
            Assert.Equal("run", (await client.RunAsync(body, signedRun, cancellationToken: timeout.Token)).Action);
            var replay = await Assert.ThrowsAsync<RpcException>(async () => await client.RunAsync(body, signedRun, cancellationToken: timeout.Token));
            Assert.Equal(StatusCode.PermissionDenied, replay.StatusCode);
            Assert.Equal(1, receiver.Calls);
            // A valid signature for one operation cannot authorize another destructive step.
            var removals = new (string Method, Func<WorkspaceRestoreCommand, Metadata, AsyncUnaryCall<WorkspaceRestoreReceipt>> Call)[]
            {
                (DevelopmentRestoreBinding.Cancel, (input, headers) => client.CancelAsync(input, headers, cancellationToken: timeout.Token)),
                (DevelopmentRestoreBinding.Cleanup, (input, headers) => client.CleanupAsync(input, headers, cancellationToken: timeout.Token)),
                (DevelopmentRestoreBinding.Release, (input, headers) => client.ReleaseAsync(input, headers, cancellationToken: timeout.Token))
            };
            foreach (var (method, call) in removals)
            {
                var changedTask = body.Clone();
                changedTask.TaskId = Guid.NewGuid().ToString("D");
                var denied = await Assert.ThrowsAsync<RpcException>(async () => await call(changedTask, SignCommand(method)));
                Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
                foreach (var (other, _) in removals)
                {
                    if (method == other) continue;
                    var wrongAction = await Assert.ThrowsAsync<RpcException>(async () => await call(body, SignCommand(other)));
                    Assert.Equal(StatusCode.PermissionDenied, wrongAction.StatusCode);
                }
            }
            Assert.Equal(1, receiver.CommandCalls);
            var initial = restore with { RequestSha256 = "" };
            Task<WorkspaceRestoreAcknowledgement> Submit() =>
                gateway.ExecuteRestoreAsync(actor, workspace, initial, WorkspaceRestoreAction.Submit, timeout.Token);
            Assert.Equal(WorkspaceArchiveFailure.Unsupported, (await Assert.ThrowsAsync<WorkspaceArchiveException>(Submit)).Failure);
            caps.Commands = true;
            await Assert.ThrowsAsync<ArgumentException>(() => gateway.ExecuteRestoreAsync(actor,
                workspace with { LifecycleVersion = 4 }, initial, WorkspaceRestoreAction.Submit, timeout.Token));
            var accepted = await Submit();
            Assert.Equal(restore, accepted.Reference);
            foreach (var removal in new[] { WorkspaceRestoreAction.Cancel, WorkspaceRestoreAction.Cleanup, WorkspaceRestoreAction.Release })
            {
                var unsupported = await Assert.ThrowsAsync<WorkspaceArchiveException>(() =>
                    gateway.ExecuteRestoreAsync(actor, workspace, accepted.Reference, removal, timeout.Token));
                Assert.Equal(WorkspaceArchiveFailure.Unsupported, unsupported.Failure);
            }
            caps.Cleanup = true;
            foreach (var operation in new[] { WorkspaceRestoreAction.Run, WorkspaceRestoreAction.Recover,
                WorkspaceRestoreAction.Cancel, WorkspaceRestoreAction.Cleanup, WorkspaceRestoreAction.Release })
            {
                var receipt = await gateway.ExecuteRestoreAsync(actor, workspace, accepted.Reference, operation, timeout.Token);
                Assert.Equal(accepted with { Action = operation }, receipt);
            }
            receiver.Corrupt = true;
            Assert.Equal(WorkspaceArchiveFailure.Integrity, (await Assert.ThrowsAsync<WorkspaceArchiveException>(Submit)).Failure);
            Assert.Equal(WorkspaceArchiveFailure.Integrity, (await Assert.ThrowsAsync<WorkspaceArchiveException>(Observe)).Failure);
        }
        finally { directory.Delete(recursive: true); }
    }

    public sealed class RestoreCapabilities : AgentService.AgentServiceBase
    {
        public bool Enabled { get; set; }
        public bool Commands { get; set; }
        public bool Cleanup { get; set; }
        public override Task<CapabilitiesResponse> GetCapabilities(Google.Protobuf.WellKnownTypes.Empty request, ServerCallContext context)
        {
            var reply = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = 101 };
            reply.Capabilities.Add(DevelopmentArchiveBinding.Capability);
            if (Cleanup) reply.Capabilities.Add(DevelopmentRestoreBinding.CleanupCapability);
            if (Commands) reply.Capabilities.Add(DevelopmentRestoreBinding.CommandCapability);
            if (Enabled) reply.Capabilities.Add(DevelopmentRestoreBinding.Capability);
            return Task.FromResult(reply);
        }
    }

    public sealed class RestoreReceiver : DevelopmentRestoreService.DevelopmentRestoreServiceBase
    {
        public bool Corrupt { get; set; }
        public int Calls { get; private set; }
        public int CommandCalls { get; private set; }
        public string? LastToken { get; private set; }
        public override Task<WorkspaceRestoreReceipt> Run(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "run");

        public override Task<WorkspaceRestoreReceipt> Submit(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "submit");

        public override Task<WorkspaceRestoreReceipt> Recover(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "recover");

        public override Task<WorkspaceRestoreReceipt> Cancel(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "cancel");

        public override Task<WorkspaceRestoreReceipt> Cleanup(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "cleanup");

        public override Task<WorkspaceRestoreReceipt> Release(WorkspaceRestoreCommand request, ServerCallContext context) =>
            Acknowledge(request, "release");

        private Task<WorkspaceRestoreReceipt> Acknowledge(WorkspaceRestoreCommand request, string action)
        {
            CommandCalls++;
            var observation = new WorkspaceRestoreObservationRequest { TaskId = request.TaskId,
                Verification = request.Verification, RequestSha256 = new string('b', 64) };
            return Task.FromResult(new WorkspaceRestoreReceipt { TaskId = request.TaskId, Action = action,
                RequestSha256 = observation.RequestSha256,
                SubmissionSha256 = Corrupt ? "" : DevelopmentRestoreBinding.SubmissionHash(observation) });
        }

        public override Task<WorkspaceRestoreObservation> Observe(WorkspaceRestoreObservationRequest request, ServerCallContext context)
        {
            Calls++;
            LastToken = context.RequestHeaders.GetValue("x-whaledeck-capability");
            return Task.FromResult(new WorkspaceRestoreObservation { TaskId = request.TaskId, Status = "Cleaning",
                RequestSha256 = request.RequestSha256, SubmissionSha256 = Corrupt ? "" : DevelopmentRestoreBinding.SubmissionHash(request) });
        }
    }
}
