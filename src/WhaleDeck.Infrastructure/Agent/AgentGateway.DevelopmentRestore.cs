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

public sealed partial class AgentGateway : IWorkspaceRestoreObserver, IWorkspaceRestoreExecutor
{
    private static void RequireStoppedRestore(WorkspaceDefinition workspace, WorkspaceRestoreReference restore)
    {
        if (workspace.State != WorkspaceStorageAllocation.Allocated || workspace.LifecycleState != WorkspaceLifecycle.Stopped ||
            workspace.LifecycleVersion != restore.Verification.ExpectedEpoch || restore.Verification.ExpectedEpoch < 2)
            throw new ArgumentException("WORKSPACE_RESTORE_BINDING_INVALID");
    }

    public async Task<WorkspaceRestoreAcknowledgement> ExecuteRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRestoreReference restore, WorkspaceRestoreAction action, CancellationToken token)
    {
        RequireStoppedRestore(workspace, restore);
        var method = action switch
        {
            WorkspaceRestoreAction.Submit => DevelopmentRestoreBinding.Submit,
            WorkspaceRestoreAction.Run => DevelopmentRestoreBinding.Run,
            WorkspaceRestoreAction.Recover => DevelopmentRestoreBinding.Recover,
            WorkspaceRestoreAction.Cancel => DevelopmentRestoreBinding.Cancel,
            WorkspaceRestoreAction.Cleanup => DevelopmentRestoreBinding.Cleanup,
            WorkspaceRestoreAction.Release => DevelopmentRestoreBinding.Release,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var request = new WorkspaceRestoreCommand
        {
            TaskId = restore.TaskId.ToString("D"), RequestSha256 = restore.RequestSha256,
            Verification = BuildArchiveRequest(actor, workspace, restore.Verification)
        };
        if (!DevelopmentRestoreBinding.IsCommand(method, request)) throw new ArgumentException("WORKSPACE_RESTORE_BINDING_INVALID");
        try
        {
            var caps = await _agent.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token);
            if (!DevelopmentRestoreBinding.IsSupported(caps) || !caps.Capabilities.Contains(DevelopmentRestoreBinding.CommandCapability) ||
                (action is WorkspaceRestoreAction.Cancel or WorkspaceRestoreAction.Cleanup or WorkspaceRestoreAction.Release &&
                 !caps.Capabilities.Contains(DevelopmentRestoreBinding.CleanupCapability)))
                throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Unsupported);
            if (_capabilityKey is not { Length: >= 32 }) throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Unconfirmed);
            var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N");
            var payload = DevelopmentRestoreBinding.CommandPayload(expires, nonce, method, DevelopmentRestoreBinding.CommandHash(request));
            var signature = HMACSHA256.HashData(_capabilityKey, Encoding.UTF8.GetBytes(payload));
            var headers = new Metadata { { "x-whaledeck-capability", $"{expires}.{nonce}.{Convert.ToHexString(signature)}" } };
            var client = new DevelopmentRestoreService.DevelopmentRestoreServiceClient(_channel);
            var deadline = DateTime.UtcNow.AddMinutes(122);
            using var call = action switch
            {
                WorkspaceRestoreAction.Submit => client.SubmitAsync(request, headers, deadline, token),
                WorkspaceRestoreAction.Run => client.RunAsync(request, headers, deadline, token),
                WorkspaceRestoreAction.Recover => client.RecoverAsync(request, headers, deadline, token),
                WorkspaceRestoreAction.Cancel => client.CancelAsync(request, headers, deadline, token),
                WorkspaceRestoreAction.Cleanup => client.CleanupAsync(request, headers, deadline, token),
                WorkspaceRestoreAction.Release => client.ReleaseAsync(request, headers, deadline, token),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            var reply = await call.ResponseAsync;
            if (!DevelopmentRestoreBinding.MatchesCommand(method, request, reply))
                throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
            return new(restore with { RequestSha256 = reply.RequestSha256 }, reply.SubmissionSha256, action);
        }
        catch (RpcException error)
        {
            token.ThrowIfCancellationRequested();
            // A lost response cannot establish whether the write happened.
            throw new WorkspaceArchiveException(error.StatusCode switch
            {
                StatusCode.Unimplemented => WorkspaceArchiveFailure.Unsupported,
                StatusCode.DataLoss => WorkspaceArchiveFailure.Integrity,
                _ => WorkspaceArchiveFailure.Unconfirmed
            });
        }
    }

    public async Task<WorkspaceRestoreState> ObserveRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRestoreReference restore, CancellationToken token)
    {
        RequireStoppedRestore(workspace, restore);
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
