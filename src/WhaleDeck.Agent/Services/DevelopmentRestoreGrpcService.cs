using System.ComponentModel;
using System.Text.Json;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class DevelopmentRestoreGrpcService(BoundedProcessRunner processes)
    : DevelopmentRestoreService.DevelopmentRestoreServiceBase
{
    private static readonly SemaphoreSlim Slots = new(4, 4);
    private static readonly HashSet<int> ExpectedErrors = [2];

    private static readonly SemaphoreSlim CommandSlots = new(2, 2);

    public override Task<WorkspaceRestoreReceipt> Submit(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Submit, request, context);

    public override Task<WorkspaceRestoreReceipt> Run(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Run, request, context);

    public override Task<WorkspaceRestoreReceipt> Recover(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Recover, request, context);

    public override Task<WorkspaceRestoreReceipt> Cancel(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Cancel, request, context);

    public override Task<WorkspaceRestoreReceipt> Cleanup(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Cleanup, request, context);

    public override Task<WorkspaceRestoreReceipt> Release(WorkspaceRestoreCommand request, ServerCallContext context) =>
        Execute(DevelopmentRestoreBinding.Release, request, context);

    private async Task<WorkspaceRestoreReceipt> Execute(string method, WorkspaceRestoreCommand request, ServerCallContext context)
    {
        if (!DevelopmentRestoreBinding.IsCommand(method, request)) throw Error(StatusCode.InvalidArgument, "INVALID");
        if (!await CommandSlots.WaitAsync(0, context.CancellationToken)) throw Error(StatusCode.ResourceExhausted, "BUSY");
        try
        {
            var result = await processes.RunAsync("/usr/bin/sudo", ["-n", "/usr/local/libexec/whaledeck-privileged",
                "development-restore-" + DevelopmentRestoreBinding.ActionName(method), Guid.NewGuid().ToString("N")],
                DevelopmentRestoreBinding.CommandInput(method, request), TimeSpan.FromMinutes(121),
                "WORKSPACE_RESTORE_HELPER_UNAVAILABLE", context.CancellationToken, acceptedExitCodes: ExpectedErrors);
            if (result.ExitCode != 0) throw Error(StatusCode.FailedPrecondition, "UNCONFIRMED");
            return DevelopmentRestoreBinding.ParseCommand(method, request, result.StandardOutput);
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw Error(StatusCode.DataLoss, "RECEIPT_INVALID"); }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "HELPER_UNAVAILABLE"); }
        finally { CommandSlots.Release(); }
    }

    public override async Task<WorkspaceRestoreObservation> Observe(WorkspaceRestoreObservationRequest request,
        ServerCallContext context)
    {
        if (!DevelopmentRestoreBinding.IsValid(request)) throw Error(StatusCode.InvalidArgument, "INVALID");
        if (!await Slots.WaitAsync(0, context.CancellationToken)) throw Error(StatusCode.ResourceExhausted, "BUSY");
        try
        {
            var result = await processes.RunAsync("/usr/bin/sudo", ["-n", "/usr/local/libexec/whaledeck-privileged",
                "development-restore-observe", Guid.NewGuid().ToString("N")], DevelopmentRestoreBinding.HostInput(request),
                TimeSpan.FromSeconds(20), "WORKSPACE_RESTORE_HELPER_UNAVAILABLE", context.CancellationToken,
                acceptedExitCodes: ExpectedErrors);
            if (result.ExitCode != 0) throw Error(StatusCode.FailedPrecondition, "UNCONFIRMED");
            return DevelopmentRestoreBinding.Parse(request, result.StandardOutput);
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw Error(StatusCode.DataLoss, "RECEIPT_INVALID"); }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "HELPER_UNAVAILABLE"); }
        finally { Slots.Release(); }
    }

    private static RpcException Error(StatusCode status, string reason) =>
        new(new Status(status, "WORKSPACE_RESTORE_" + reason));
}
