using System.Collections.Immutable;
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

public sealed partial class AgentGateway : IWorkspaceRunnerGateway, IWorkspaceTestArtifactGateway
{
    public async Task<WorkspaceRunnerFeatures> GetFeaturesAsync(WorkspaceRunInput input, CancellationToken token)
    {
        if (await GetRunnerCapabilitiesAsync(token) is not { } caps) return default;
        var tests = input.Task == "test";
        var reports = input.Task != "ide";
        return new(DevelopmentRunnerBinding.SupportsSharedBudget(caps),
            tests && input.Runtime == "dotnet" && DevelopmentRunnerBinding.SupportsTrxBundle(caps),
            tests && DevelopmentRunnerBinding.SupportsCoverage(caps),
            reports && DevelopmentRunnerBinding.SupportsSource(caps),
            reports && DevelopmentRunnerBinding.SupportsDiagnostics(caps),
            input.Runtime == "dotnet" && DevelopmentRunnerBinding.SupportsDiagnosticLocations(caps),
            (input.Runtime == "dotnet" || tests && input.Runtime is "node" or "python") &&
                DevelopmentRunnerBinding.SupportsStackFrames(caps, input.Runtime),
            reports && DevelopmentRunnerBinding.SupportsDependencyLocks(caps),
            input is { Runtime: "python", Task: "test" } && DevelopmentRunnerBinding.SupportsPythonTests(caps),
            reports && DevelopmentRunnerBinding.SupportsResourceTimeline(caps),
            reports && DevelopmentRunnerBinding.SupportsIsolatedParallel(caps),
            reports && DevelopmentRunnerBinding.SupportsLiveOutput(caps),
            DevelopmentRunnerBinding.SupportsPostgresService(caps));
    }

    public Task<bool> SupportsSharedBudgetAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsSharedBudget, token);

    public Task<bool> SupportsStackFramesAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsStackFrames, token);

    public Task<bool> SupportsNodeStackFramesAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsNodeStackFrames, token);

    public Task<bool> SupportsDiagnosticLocationsAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsDiagnosticLocations, token);

    public Task<bool> SupportsDiagnosticsAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsDiagnostics, token);

    public Task<bool> SupportsResourceTimelineAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsResourceTimeline, token);

    public Task<bool> SupportsLiveOutputAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsLiveOutput, token);

    public Task<bool> SupportsSourceAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsSource, token);

    public Task<bool> SupportsCoverageAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsCoverage, token);

    public Task<bool> SupportsTrxBundleAsync(CancellationToken token) =>
        SupportsRunnerCapabilityAsync(DevelopmentRunnerBinding.SupportsTrxBundle, token);

    private async Task<bool> SupportsRunnerCapabilityAsync(Func<CapabilitiesResponse, bool> supported, CancellationToken token) =>
        await GetRunnerCapabilitiesAsync(token) is { } caps && supported(caps);

    private async Task<CapabilitiesResponse?> GetRunnerCapabilitiesAsync(CancellationToken token)
    {
        try
        {
            return await _agent.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token);
        }
        catch (RpcException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<WorkspaceRunnerReceipt> StartAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token) => WorkspaceRunAsync(actor, workspace, command, DevelopmentRunnerBinding.Start, token);

    public Task<WorkspaceRunnerReceipt> ObserveAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token) => WorkspaceRunAsync(actor, workspace, command, DevelopmentRunnerBinding.Observe, token);

    public async Task<WorkspaceResourceTimeline?> ReadLiveResourcesAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, CancellationToken token) =>
        (await ReadLiveTelemetryAsync(actor, workspace, command, token)).Timeline;

    public async Task<WorkspaceRunnerTelemetry> ReadLiveTelemetryAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var request = CreateWorkspaceRunRequest(actor, workspace, command);
        try
        {
            if (await GetRunnerCapabilitiesAsync(deadline.Token) is not { } caps || !DevelopmentRunnerBinding.SupportsLiveResources(caps) ||
                request.ParallelSlot != 0 && !DevelopmentRunnerBinding.SupportsIsolatedParallel(caps) ||
                request.CaptureOutput && !DevelopmentRunnerBinding.SupportsLiveOutput(caps) ||
                request.WorkspaceServices && !DevelopmentRunnerBinding.SupportsPostgresService(caps))
                throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Unsupported);
            var headers = SignWorkspaceRun(DevelopmentRunnerBinding.ReadLiveResources, DevelopmentRunnerBinding.Hash(request));
            var client = new DevelopmentRunnerService.DevelopmentRunnerServiceClient(_channel);
            var receipt = await client.ReadLiveResourcesAsync(request, headers, DateTime.UtcNow.AddSeconds(9), deadline.Token);
            if (!DevelopmentRunnerBinding.MatchesLiveResources(request, receipt))
                throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Integrity);
            return new(MapResourceTimeline(receipt.ResourceTimeline), receipt.OutputLog is { } output
                ? new([.. output.Items.Select(item => new WorkspaceOutputEvent((int)item.Sequence, (int)item.ElapsedMs,
                    item.Stream, item.Kind, item.HasCode ? item.Code : null, item.HasCount ? (int)item.Count : null))], output.Limited)
                : null);
        }
        catch (RpcException failure) when (!token.IsCancellationRequested)
        {
            throw new WorkspaceRunnerException(failure.StatusCode switch
            {
                StatusCode.NotFound or StatusCode.Aborted or StatusCode.ResourceExhausted => WorkspaceRunnerFailure.NotFound,
                StatusCode.Unimplemented => WorkspaceRunnerFailure.Unsupported,
                StatusCode.DataLoss => WorkspaceRunnerFailure.Integrity,
                _ => WorkspaceRunnerFailure.Retryable
            });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable); }
    }

    public Task<WorkspaceRunnerReceipt> CancelAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token) => WorkspaceRunAsync(actor, workspace, command, DevelopmentRunnerBinding.Cancel, token);

    public Task<WorkspaceRunnerReceipt> ReclaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token) => WorkspaceRunAsync(actor, workspace, command, DevelopmentRunnerBinding.Reclaim, token);

    private async Task<WorkspaceRunnerReceipt> WorkspaceRunAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, string method, CancellationToken token)
    {
        try { return await WorkspaceRunCoreAsync(actor, workspace, command, method, token); }
        catch (RpcException error) when (command.RequireControl)
        {
            throw new WorkspaceRunnerException(error.StatusCode switch
            {
                StatusCode.NotFound => WorkspaceRunnerFailure.NotFound,
                StatusCode.Unimplemented => WorkspaceRunnerFailure.Unsupported,
                StatusCode.DataLoss when error.Status.Detail is "WORKSPACE_RUN_INTERRUPTED" or "WORKSPACE_RUN_CLEANUP_UNCONFIRMED" =>
                    WorkspaceRunnerFailure.Interrupted,
                _ => WorkspaceRunnerFailure.Retryable
            });
        }
    }

    private async Task<WorkspaceRunnerReceipt> WorkspaceRunCoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, string method, CancellationToken token)
    {
        var request = CreateWorkspaceRunRequest(actor, workspace, command);
        var caps = await _agent.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token);
        if (method == DevelopmentRunnerBinding.Start && command.UseSharedBudget && !DevelopmentRunnerBinding.SupportsSharedBudget(caps))
            throw new WorkspaceRunnerException(WorkspaceRunnerFailure.SharedBudgetRequired);
        if (DevelopmentRunnerBinding.RequiresRestoreSupport(request) && !DevelopmentRunnerBinding.SupportsRestore(caps))
            throw new WorkspaceRunnerException(WorkspaceRunnerFailure.RestoreRequired);
        if (!DevelopmentRunnerBinding.IsSupported(caps, method) ||
            request.ParallelSlot != 0 && !DevelopmentRunnerBinding.SupportsIsolatedParallel(caps) ||
            DevelopmentRunnerBinding.IsTrxBundle(request) && !DevelopmentRunnerBinding.SupportsTrxBundle(caps) ||
            DevelopmentRunnerBinding.IsCoverage(request) && !DevelopmentRunnerBinding.SupportsCoverage(caps) ||
            request.CaptureSource && !DevelopmentRunnerBinding.SupportsSource(caps) ||
            request.CaptureDependencyLocks && !DevelopmentRunnerBinding.SupportsDependencyLocks(caps) ||
            request.Runtime == "python" && !DevelopmentRunnerBinding.SupportsPythonTests(caps) ||
            request.CaptureDiagnostics && !DevelopmentRunnerBinding.SupportsDiagnostics(caps) ||
            request.CaptureResourceTimeline && !DevelopmentRunnerBinding.SupportsResourceTimeline(caps) ||
            request.CaptureOutput && !DevelopmentRunnerBinding.SupportsLiveOutput(caps) ||
            request.WorkspaceServices && !DevelopmentRunnerBinding.SupportsPostgresService(caps) ||
            request.CaptureDiagnosticLocations && !DevelopmentRunnerBinding.SupportsDiagnosticLocations(caps) ||
            request.CaptureStackFrames && !DevelopmentRunnerBinding.SupportsStackFrames(caps, request.Runtime) ||
            request.Runtime == "code-server" && !DevelopmentRunnerBinding.SupportsIde(caps) ||
            command.RequireControl && !DevelopmentRunnerBinding.IsSupported(caps, DevelopmentRunnerBinding.Reclaim) ||
            DevelopmentRunnerBinding.ReportFormat(request) is not null &&
            (caps.ProtocolMinor < DevelopmentRunnerBinding.ReportProtocolMinor ||
                !caps.Capabilities.Contains(DevelopmentRunnerBinding.ReportCapability) ||
                method == DevelopmentRunnerBinding.Start && command.ReportRetentionDays is not null &&
                (caps.ProtocolMinor < DevelopmentRunnerBinding.ArtifactTransferProtocolMinor ||
                    !caps.Capabilities.Contains(DevelopmentRunnerBinding.ArtifactTransferCapability))))
            throw new RpcException(new Status(StatusCode.Unimplemented, "WORKSPACE_RUN_CAPABILITY_UNAVAILABLE"));
        var headers = SignWorkspaceRun(method, DevelopmentRunnerBinding.Hash(request));
        var client = new DevelopmentRunnerService.DevelopmentRunnerServiceClient(_channel);
        var seconds = method switch
        {
            DevelopmentRunnerBinding.Start => DevelopmentRunnerBinding.PreparationSeconds + command.DeadlineSeconds,
            DevelopmentRunnerBinding.Observe => DevelopmentRunnerBinding.ObserveSeconds,
            _ => DevelopmentRunnerBinding.ControlSeconds
        };
        var deadline = DateTime.UtcNow.AddSeconds(5 + seconds);
        var receipt = await (method switch
        {
            DevelopmentRunnerBinding.Start => client.StartAsync(request, headers, deadline, token),
            DevelopmentRunnerBinding.Observe => client.ObserveAsync(request, headers, deadline, token),
            DevelopmentRunnerBinding.Cancel => client.CancelAsync(request, headers, deadline, token),
            DevelopmentRunnerBinding.Reclaim => client.ReclaimAsync(request, headers, deadline, token),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        });
        if (!DevelopmentRunnerBinding.Matches(request, receipt))
            throw new RpcException(new Status(StatusCode.DataLoss, "WORKSPACE_RUN_RECEIPT_INVALID"));
        var manifest = receipt.TestReport;
        return new(command.RunId, receipt.RequestSha256, receipt.Status, receipt.HasRuntimeExitCode ? receipt.RuntimeExitCode : null,
            manifest is null ? null : new(System.Enum.Parse<WorkspaceTestFormat>(manifest.Format), manifest.State,
                (int)manifest.Size, manifest.Sha256),
            receipt.Source is { } source ? new(source.Fingerprint, source.HasChangedDuringRun ? source.ChangedDuringRun : null,
                source.DependencyLocks is { } locks ? new([.. locks.Files.Select(file => new WorkspaceDependencyLock(file.File, file.Sha256))],
                    locks.Limited) : null) : null,
            receipt.Diagnostics is { } diagnostics ? new((long)diagnostics.OutputBytes, (int)diagnostics.ScannedBytes,
                (int)diagnostics.ScanLimitBytes, diagnostics.ScanLimited, [.. diagnostics.UntrustedErrorCodes],
                diagnostics.ErrorCodesLimited, [.. diagnostics.UntrustedCategories], (int)diagnostics.ResourceSamples,
                diagnostics.ResourceMaxima.ToImmutableSortedDictionary(item => item.Key, item => (long)item.Value, StringComparer.Ordinal),
                diagnostics.Locations is { } locations ? new(
                    [.. locations.Items.Select(item => new WorkspaceRunnerDiagnosticLocation(item.File, (int)item.Line, (int)item.Column, item.Code))],
                    locations.Limited) : null,
                diagnostics.StackFrames is { } frames ? new(
                    [.. frames.Items.Select(item => new WorkspaceRunnerStackFrame(item.File, (int)item.Line,
                        item.HasColumn ? (int)item.Column : null))],
                    frames.Limited) : null,
                MapResourceTimeline(diagnostics.ResourceTimeline)) : null);
    }

    private static WorkspaceResourceTimeline? MapResourceTimeline(WorkspaceRunResourceTimeline? timeline) =>
        timeline is null ? null : new(
            [.. timeline.Points.Select(item => new WorkspaceResourcePoint((int)item.ElapsedMs,
                (long)item.CpuUsageUsec, (long)item.MemoryCurrentBytes))], timeline.Limited);

    private static WorkspaceRunRequest CreateWorkspaceRunRequest(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command)
    {
        if (workspace.State != WorkspaceStorageAllocation.Allocated || actor.Subject != workspace.OwnerSubject ||
            workspace.Budget.DiskMiB is < 256 or > WorkspaceRegistrationPolicy.MaximumWorkspaceDiskMiB ||
            command.Arguments is not { Length: > 0 and <= 64 } || command.Arguments.Any(arg => arg is null) ||
            command.CpuMillis < 100 || command.CpuMillis > workspace.Budget.CpuMillis ||
            command.MemoryMiB < 128 || command.MemoryMiB > workspace.Budget.MemoryMiB ||
            command.DeadlineSeconds is < 1 or > 3600 || !workspace.Environment.Runtimes.Any(pin => pin.Key == command.Runtime) ||
            (command.CaptureOutput || workspace.Environment.Services is not null) && (!command.RequireControl || !command.UseSharedBudget) ||
            command.ParallelSlot is < 0 or > 2 || command.ParallelSlot != 0 && (!command.UseSharedBudget || !command.RequireControl))
            throw new ArgumentException("WORKSPACE_RUN_BINDING_INVALID");

        var request = new WorkspaceRunRequest
        {
            Storage = new()
            {
                WorkspaceId = workspace.Id.ToString("D"), StorageRootId = workspace.StorageRootId,
                EnvironmentSha256 = workspace.EnvironmentSha256, DiskMib = (uint)workspace.Budget.DiskMiB,
                ActorSubject = actor.Subject, TraceId = actor.TraceId
            },
            RunId = command.RunId.ToString("N"), EnvironmentJson = DevelopmentWorkspaces.EncodeEnvironment(workspace.Environment),
            Runtime = command.Runtime, CpuMillis = (uint)command.CpuMillis, MemoryMib = (uint)command.MemoryMiB,
            DeadlineSeconds = (uint)command.DeadlineSeconds, CaptureSource = command.CaptureSource,
            CaptureDiagnostics = command.CaptureDiagnostics,
            CaptureDiagnosticLocations = command.CaptureDiagnosticLocations,
            CaptureStackFrames = command.CaptureStackFrames,
            CaptureDependencyLocks = command.CaptureDependencyLocks,
            CaptureResourceTimeline = command.CaptureResourceTimeline,
            ParallelSlot = (uint)command.ParallelSlot,
            CaptureOutput = command.CaptureOutput,
            WorkspaceServices = workspace.Environment.Services is not null
        };
        request.Argv.AddRange(command.Arguments);
        if (!DevelopmentRunnerBinding.IsValid(request) || command.UseCoverage != DevelopmentRunnerBinding.IsCoverage(request))
            throw new ArgumentException("WORKSPACE_RUN_BINDING_INVALID");
        return request;
    }

    private Metadata SignWorkspaceRun(string method, string hash)
    {
        if (_capabilityKey is not { Length: >= 32 })
            throw new RpcException(new Status(StatusCode.PermissionDenied, "WORKSPACE_RUN_CAPABILITY_UNAVAILABLE"));

        var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var payload = DevelopmentRunnerBinding.Payload(expires, nonce, method, hash);
        var signature = HMACSHA256.HashData(_capabilityKey, Encoding.UTF8.GetBytes(payload));
        return new Metadata { { "x-whaledeck-capability", $"{expires}.{nonce}.{Convert.ToHexString(signature)}" } };
    }
}
