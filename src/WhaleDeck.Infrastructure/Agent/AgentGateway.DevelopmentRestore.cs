using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWorkspaceRestoreObserver
{
    public async Task<WorkspaceRestoreState> ObserveRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRestoreReference restore, CancellationToken token)
    {
        if (workspace.State != WorkspaceStorageAllocation.Allocated || workspace.LifecycleState != WorkspaceLifecycle.Stopped ||
            workspace.LifecycleVersion != restore.Verification.ExpectedEpoch || restore.Verification.ExpectedEpoch < 2)
            throw new ArgumentException("WORKSPACE_RESTORE_BINDING_INVALID");
        var request = new WorkspaceRestoreObservationRequest
        {
            TaskId = restore.TaskId.ToString("D"), RequestSha256 = restore.RequestSha256,
            Verification = BuildArchiveRequest(actor, workspace, restore.Verification)
        };
        if (!DevelopmentRestoreBinding.IsValid(request)) throw new ArgumentException("WORKSPACE_RESTORE_BINDING_INVALID");
        try
        {
            var caps = await _agent.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token);
            if (!DevelopmentRestoreBinding.IsSupported(caps)) throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Unsupported);
            if (_capabilityKey is not { Length: >= 32 }) throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Unconfirmed);
            var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N");
            var payload = DevelopmentRestoreBinding.Payload(expires, nonce, DevelopmentRestoreBinding.Observe, DevelopmentRestoreBinding.Hash(request));
            var signature = HMACSHA256.HashData(_capabilityKey, Encoding.UTF8.GetBytes(payload));
            var headers = new Metadata { { "x-whaledeck-capability", $"{expires}.{nonce}.{Convert.ToHexString(signature)}" } };
            var client = new DevelopmentRestoreService.DevelopmentRestoreServiceClient(_channel);
            var reply = await client.ObserveAsync(request, headers, DateTime.UtcNow.AddSeconds(25), token);
            if (!DevelopmentRestoreBinding.Matches(request, reply)) throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
            return new(restore.TaskId, reply.RequestSha256, reply.SubmissionSha256, reply.Status);
        }
        catch (RpcException error)
        {
            token.ThrowIfCancellationRequested();
            throw new WorkspaceArchiveException(error.StatusCode switch
            {
                StatusCode.Unimplemented => WorkspaceArchiveFailure.Unsupported,
                StatusCode.DataLoss => WorkspaceArchiveFailure.Integrity,
                StatusCode.Unavailable or StatusCode.ResourceExhausted or StatusCode.DeadlineExceeded => WorkspaceArchiveFailure.Retryable,
                _ => WorkspaceArchiveFailure.Unconfirmed
            });
        }
    }
}
