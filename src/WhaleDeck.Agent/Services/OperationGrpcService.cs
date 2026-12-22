using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class OperationGrpcService(OperationStore store, OperationCoordinator coordinator) : OperationService.OperationServiceBase
{
    public override Task<OperationHandle> GetOperation(OperationRequest request, ServerCallContext context) =>
        Task.FromResult(store.Get(request.OperationId) ?? throw new RpcException(new Status(StatusCode.NotFound, "Operation was not found.")));

    public override Task<OperationHandle> GetMaintenanceStatus(Empty request, ServerCallContext context) =>
        Task.FromResult(store.GetMaintenance());

    public override Task<OperationHandle> CancelOperation(OperationRequest request, ServerCallContext context)
    {
        var operation = store.Get(request.OperationId)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "Operation was not found."));
        if (operation.State == OperationState.Canceled) return Task.FromResult(operation);
        if (operation.State is OperationState.Succeeded or OperationState.Failed or OperationState.RolledBack)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Completed operations cannot be canceled."));
        }
        var accepted = coordinator.RequestCancellation(operation.OperationId);
        return Task.FromResult(store.RecordCancellation(operation.OperationId, accepted));
    }

    public override async Task WatchOperation(OperationRequest request, IServerStreamWriter<OperationHandle> responseStream, ServerCallContext context)
    {
        (OperationState State, string Phase, int Progress)? previous = null;
        while (!context.CancellationToken.IsCancellationRequested)
        {
            var operation = store.Get(request.OperationId)
                ?? throw new RpcException(new Status(StatusCode.NotFound, "Operation was not found."));
            var progress = (operation.State, operation.Phase, operation.ProgressPercent);
            if (progress != previous)
            {
                await responseStream.WriteAsync(operation);
                previous = progress;
            }
            if (operation.State is OperationState.Succeeded or OperationState.Failed or OperationState.RolledBack or OperationState.Canceled)
            {
                return;
            }
            await Task.Delay(500, context.CancellationToken);
        }
    }
}
