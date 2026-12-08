using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class DevelopmentRunnerGrpcService(BoundedProcessRunner processes) : DevelopmentRunnerService.DevelopmentRunnerServiceBase
{
    private static readonly HashSet<int> HelperExitCodes = [1, 2];
    private static readonly SemaphoreSlim ArtifactReaders = new(2, 2);
    private static readonly SemaphoreSlim LiveResourceReaders = new(4, 4);

    public override Task<WorkspaceRunReceipt> Start(WorkspaceRunRequest request, ServerCallContext context) =>
        ExecuteAsync(request, "start", context.CancellationToken);

    public override Task<WorkspaceRunReceipt> Observe(WorkspaceRunRequest request, ServerCallContext context) =>
        ExecuteAsync(request, "observe", context.CancellationToken);

    public override async Task<WorkspaceRunLiveResourceReceipt> ReadLiveResources(WorkspaceRunRequest request, ServerCallContext context)
    {
        if (!request.CaptureResourceTimeline || !DevelopmentRunnerBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_RUN_REQUEST_INVALID");
        if (!await LiveResourceReaders.WaitAsync(0, context.CancellationToken))
            throw Error(StatusCode.ResourceExhausted, "WORKSPACE_RUN_RESOURCES_BUSY");
        try
        {
            var input = Encoding.UTF8.GetBytes(DevelopmentRunnerBinding.HostInput(request));
            var result = await BoundedProcessRunner.RunWithInputAsync("/usr/bin/sudo", HelperArguments("resources"),
                (stream, cancellation) => stream.WriteAsync(input, cancellation).AsTask(), TimeSpan.FromSeconds(8),
                context.CancellationToken);
            if (result.ExitCode == 0) return ParseLiveResources(request, result.StandardOutput);
            var rejected = Rejected(result.StandardError);
            if (rejected.Status.Detail is "WORKSPACE_RUN_BUSY" or "WORKSPACE_STORAGE_BUSY")
                throw Error(StatusCode.ResourceExhausted, "WORKSPACE_RUN_RESOURCES_BUSY");
            throw rejected;
        }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "WORKSPACE_RUN_HELPER_TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "WORKSPACE_RUN_HELPER_UNAVAILABLE"); }
        finally { LiveResourceReaders.Release(); }
    }

    internal static WorkspaceRunLiveResourceReceipt ParseLiveResources(WorkspaceRunRequest request, string output)
    {
        try
        {
            if (output.Length > DevelopmentRunOutputBinding.MaximumReceiptBytes) throw new JsonException();
            using var doc = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 5 });
            var root = doc.RootElement;
            if (root.EnumerateObject().Count() != (request.CaptureOutput ? 5 : 4)) throw new JsonException();
            var receipt = new WorkspaceRunLiveResourceReceipt
            {
                RunId = root.GetProperty("runId").GetString()!,
                RequestSha256 = root.GetProperty("requestSha256").GetString()!,
                InputSha256 = root.GetProperty("inputSha256").GetString()!
            };
            var timeline = root.GetProperty("resourceTimeline");
            if (timeline.ValueKind != JsonValueKind.Null) receipt.ResourceTimeline = ParseTimeline(timeline);
            if (request.CaptureOutput)
            {
                var outputLog = root.GetProperty("outputLog");
                if (outputLog.ValueKind != JsonValueKind.Null) receipt.OutputLog = ParseOutputLog(outputLog);
            }
            return DevelopmentRunnerBinding.MatchesLiveResources(request, receipt) ? receipt : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_RUN_RECEIPT_INVALID"); }
    }

    private static WorkspaceRunOutputLog ParseOutputLog(JsonElement value)
    {
        if (value.EnumerateObject().Count() != 2) throw new JsonException();
        var items = value.GetProperty("items");
        if (items.GetArrayLength() > DevelopmentRunOutputBinding.MaximumItems) throw new JsonException();
        var log = new WorkspaceRunOutputLog { Limited = value.GetProperty("limited").GetBoolean() };
        foreach (var item in items.EnumerateArray())
        {
            var hasCode = item.TryGetProperty("code", out var code);
            var hasCount = item.TryGetProperty("count", out var count);
            if (item.EnumerateObject().Count() != 4 + (hasCode ? 1 : 0) + (hasCount ? 1 : 0)) throw new JsonException();
            var entry = new WorkspaceRunOutputEvent
            {
                Sequence = item.GetProperty("sequence").GetUInt32(),
                ElapsedMs = item.GetProperty("elapsedMs").GetUInt32(),
                Stream = item.GetProperty("stream").GetString()!,
                Kind = item.GetProperty("kind").GetString()!
            };
            if (hasCode) entry.Code = code.GetString()!;
            if (hasCount) entry.Count = count.GetUInt32();
            log.Items.Add(entry);
        }
        return log;
    }

    public override Task<WorkspaceRunReceipt> Cancel(WorkspaceRunRequest request, ServerCallContext context) =>
        ExecuteAsync(request, "cancel", context.CancellationToken);

    public override Task<WorkspaceRunReceipt> Reclaim(WorkspaceRunRequest request, ServerCallContext context) =>
        ExecuteAsync(request, "reclaim", context.CancellationToken);

    public override async Task ReadTestArtifact(WorkspaceTestArtifactRequest request,
        IServerStreamWriter<WorkspaceTestArtifactChunk> responseStream, ServerCallContext context)
    {
        if (!DevelopmentRunnerBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_RUN_REQUEST_INVALID");
        if (!await ArtifactReaders.WaitAsync(0, context.CancellationToken))
            throw Error(StatusCode.ResourceExhausted, "WORKSPACE_RUN_REPORT_BUSY");
        try
        {
            var result = await BoundedProcessRunner.RunBinaryAsync("/usr/bin/sudo", HelperArguments("readtest"),
                DevelopmentRunnerBinding.HostInput(request), (int)request.Size, TimeSpan.FromSeconds(20), context.CancellationToken);
            if (result.ExitCode != 0) throw Rejected(result.Error);
            if (Convert.ToHexStringLower(SHA256.HashData(result.Content)) != request.ArtifactSha256)
                throw Error(StatusCode.DataLoss, "WORKSPACE_RUN_REPORT_CHANGED");
            for (var offset = 0; offset < result.Content.Length; offset += DevelopmentRunnerBinding.ArtifactChunkBytes)
            {
                var size = Math.Min(DevelopmentRunnerBinding.ArtifactChunkBytes, result.Content.Length - offset);
                await responseStream.WriteAsync(new WorkspaceTestArtifactChunk
                    { Content = ByteString.CopyFrom(result.Content, offset, size) }, context.CancellationToken);
            }
        }
        catch (InvalidDataException) { throw Error(StatusCode.DataLoss, "WORKSPACE_RUN_REPORT_CHANGED"); }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "WORKSPACE_RUN_HELPER_TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "WORKSPACE_RUN_HELPER_UNAVAILABLE"); }
        finally { ArtifactReaders.Release(); }
    }

    public override async Task<WorkspaceTestArtifactRetirement> RetireTestArtifact(WorkspaceTestArtifactRequest request,
        ServerCallContext context)
    {
        if (!DevelopmentRunnerBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_RUN_REQUEST_INVALID");
        context.CancellationToken.ThrowIfCancellationRequested();
        ProcessResult result;
        try
        {
            result = await processes.RunAsync("/usr/bin/sudo", HelperArguments("retiretest"),
                DevelopmentRunnerBinding.HostInput(request), TimeSpan.FromSeconds(20), "WORKSPACE_RUN_HELPER_UNAVAILABLE",
                CancellationToken.None, acceptedExitCodes: HelperExitCodes);
        }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "WORKSPACE_RUN_HELPER_TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "WORKSPACE_RUN_HELPER_UNAVAILABLE"); }
        if (result.ExitCode != 0) throw Rejected(result.StandardError);
        return ParseRetirement(request, result.StandardOutput);
    }

    private static string[] HelperArguments(string action) =>
        ["-n", "/usr/local/libexec/whaledeck-privileged", "development-run-" + action, Guid.NewGuid().ToString("N")];

    internal static WorkspaceTestArtifactRetirement ParseRetirement(WorkspaceTestArtifactRequest request, string output)
    {
        try
        {
            if (output.Length > 1024) throw new JsonException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 3 });
            var root = document.RootElement;
            var report = root.GetProperty("testReport");
            if (root.EnumerateObject().Count() != 4 || report.EnumerateObject().Count() != 4 ||
                report.GetProperty("state").GetString() != "Present" ||
                report.GetProperty("format").GetString() != DevelopmentRunnerBinding.ReportFormat(request.Run))
                throw new JsonException();
            var receipt = new WorkspaceTestArtifactRetirement
            {
                RunId = root.GetProperty("runId").GetString()!,
                RequestSha256 = root.GetProperty("requestSha256").GetString()!,
                InputSha256 = root.GetProperty("inputSha256").GetString()!,
                Size = report.GetProperty("size").GetUInt32(),
                ArtifactSha256 = report.GetProperty("sha256").GetString()!
            };
            return DevelopmentRunnerBinding.Matches(request, receipt) ? receipt : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_RUN_RECEIPT_INVALID"); }
    }

    private async Task<WorkspaceRunReceipt> ExecuteAsync(WorkspaceRunRequest request, string action, CancellationToken token)
    {
        if (!DevelopmentRunnerBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_RUN_REQUEST_INVALID");
        token.ThrowIfCancellationRequested();
        var seconds = action switch
        {
            "start" => DevelopmentRunnerBinding.PreparationSeconds + (int)request.DeadlineSeconds,
            "observe" => DevelopmentRunnerBinding.ObserveSeconds,
            _ => DevelopmentRunnerBinding.ControlSeconds
        };
        var arguments = new List<string>
            { "-n", "/usr/local/libexec/whaledeck-privileged", "development-run-" + action, Guid.NewGuid().ToString("N") };
        if (action == "start")
        {
            arguments.Add((seconds - 10).ToString(CultureInfo.InvariantCulture));
            arguments.Add(request.Storage.WorkspaceId.Replace("-", "", StringComparison.Ordinal));
            arguments.Add(request.CpuMillis.ToString(CultureInfo.InvariantCulture));
            arguments.Add(request.MemoryMib.ToString(CultureInfo.InvariantCulture));
            arguments.Add(request.ParallelSlot switch
            {
                1 => "branch1",
                2 => "branch2",
                _ => request.Runtime == "code-server" ? "ide" : "task"
            });
        }
        ProcessResult result;
        try
        {
            // Dispatch outlives a dropped RPC. Observe with a fresh signature
            // instead of retrying under a different run identifier.
            result = await processes.RunAsync("/usr/bin/sudo", arguments,
                DevelopmentRunnerBinding.HostInput(request), TimeSpan.FromSeconds(seconds),
                "WORKSPACE_RUN_HELPER_UNAVAILABLE", action == "observe" ? token : CancellationToken.None, acceptedExitCodes: HelperExitCodes);
        }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "WORKSPACE_RUN_HELPER_TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception)
        { throw Error(StatusCode.Unavailable, "WORKSPACE_RUN_HELPER_UNAVAILABLE"); }
        return result.ExitCode == 0 ? ParseReceipt(request, result.StandardOutput) : throw Rejected(result.StandardError);
    }

    internal static WorkspaceRunReceipt ParseReceipt(WorkspaceRunRequest request, string output)
    {
        try
        {
            if (output.Length > DevelopmentRunDiagnosticsBinding.MaximumReceiptBytes) throw new JsonException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 6 });
            var root = document.RootElement;
            var hasReport = root.TryGetProperty("testReport", out var manifest);
            var hasSource = root.TryGetProperty("source", out var source);
            var hasDiagnostics = root.TryGetProperty("diagnostics", out var diagnostics);
            if (root.EnumerateObject().Count() != 5 + (hasReport ? 1 : 0) + (hasSource ? 1 : 0) + (hasDiagnostics ? 1 : 0))
                throw new JsonException();
            var receipt = new WorkspaceRunReceipt
            {
                RunId = root.GetProperty("runId").GetString()!,
                RequestSha256 = root.GetProperty("requestSha256").GetString()!,
                InputSha256 = root.GetProperty("inputSha256").GetString()!,
                Status = root.GetProperty("status").GetString()!
            };
            var exitCode = root.GetProperty("runtimeExitCode");
            if (exitCode.ValueKind != JsonValueKind.Null) receipt.RuntimeExitCode = exitCode.GetInt32();
            if (hasReport)
            {
                var state = manifest.GetProperty("state").GetString()!;
                var present = state == "Present";
                if (manifest.EnumerateObject().Count() != (present ? 4 : 2)) throw new JsonException();
                receipt.TestReport = new()
                {
                    Format = manifest.GetProperty("format").GetString()!,
                    State = state,
                    Size = present ? manifest.GetProperty("size").GetUInt32() : 0,
                    Sha256 = present ? manifest.GetProperty("sha256").GetString()! : ""
                };
            }
            if (hasSource)
            {
                var compared = source.TryGetProperty("changedDuringRun", out var changed);
                var hasLocks = source.TryGetProperty("dependencyLocks", out var locks);
                if (source.EnumerateObject().Count() != 1 + (compared ? 1 : 0) + (hasLocks ? 1 : 0)) throw new JsonException();
                receipt.Source = new() { Fingerprint = source.GetProperty("fingerprint").GetString()! };
                if (compared) receipt.Source.ChangedDuringRun = changed.GetBoolean();
                if (hasLocks)
                {
                    if (locks.EnumerateObject().Count() != 2) throw new JsonException();
                    receipt.Source.DependencyLocks = new() { Limited = locks.GetProperty("limited").GetBoolean() };
                    foreach (var file in locks.GetProperty("files").EnumerateArray())
                    {
                        if (file.EnumerateObject().Count() != 2) throw new JsonException();
                        receipt.Source.DependencyLocks.Files.Add(new WorkspaceRunDependencyLock
                        {
                            File = file.GetProperty("file").GetString() ?? throw new JsonException(),
                            Sha256 = file.GetProperty("sha256").GetString() ?? throw new JsonException()
                        });
                    }
                }
            }
            if (hasDiagnostics) receipt.Diagnostics = ParseDiagnostics(diagnostics);
            return DevelopmentRunnerBinding.Matches(request, receipt) ? receipt : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_RUN_RECEIPT_INVALID"); }
    }

    private static WorkspaceRunDiagnostics ParseDiagnostics(JsonElement source)
    {
        var hasLocations = source.TryGetProperty("locations", out var locations);
        var hasStackFrames = source.TryGetProperty("stackFrames", out var stackFrames);
        var hasTimeline = source.TryGetProperty("resourceTimeline", out var timeline);
        if (source.EnumerateObject().Count() != 9 + (hasLocations ? 1 : 0) + (hasStackFrames ? 1 : 0) + (hasTimeline ? 1 : 0))
            throw new JsonException();
        var result = new WorkspaceRunDiagnostics
        {
            OutputBytes = source.GetProperty("outputBytes").GetUInt64(),
            ScannedBytes = source.GetProperty("scannedBytes").GetUInt32(),
            ScanLimitBytes = source.GetProperty("scanLimitBytes").GetUInt32(),
            ScanLimited = source.GetProperty("scanLimited").GetBoolean(),
            ErrorCodesLimited = source.GetProperty("errorCodesLimited").GetBoolean(),
            ResourceSamples = source.GetProperty("resourceSamples").GetUInt32()
        };
        result.UntrustedErrorCodes.AddRange(source.GetProperty("untrustedErrorCodes").EnumerateArray()
            .Select(item => item.GetString() ?? throw new JsonException()));
        result.UntrustedCategories.AddRange(source.GetProperty("untrustedCategories").EnumerateArray()
            .Select(item => item.GetString() ?? throw new JsonException()));
        foreach (var item in source.GetProperty("resourceMaxima").EnumerateObject())
            result.ResourceMaxima.Add(item.Name, item.Value.GetUInt64());
        if (hasTimeline) result.ResourceTimeline = ParseTimeline(timeline);
        if (hasLocations)
        {
            if (locations.EnumerateObject().Count() != 2) throw new JsonException();
            result.Locations = new() { Limited = locations.GetProperty("limited").GetBoolean() };
            foreach (var item in locations.GetProperty("items").EnumerateArray())
            {
                if (item.EnumerateObject().Count() != 4) throw new JsonException();
                result.Locations.Items.Add(new WorkspaceRunDiagnosticLocation
                {
                    File = item.GetProperty("file").GetString()!,
                    Line = item.GetProperty("line").GetUInt32(),
                    Column = item.GetProperty("column").GetUInt32(),
                    Code = item.GetProperty("code").GetString()!
                });
            }
        }
        if (hasStackFrames)
        {
            if (stackFrames.EnumerateObject().Count() != 2) throw new JsonException();
            result.StackFrames = new() { Limited = stackFrames.GetProperty("limited").GetBoolean() };
            foreach (var item in stackFrames.GetProperty("items").EnumerateArray())
            {
                var hasColumn = item.TryGetProperty("column", out var column);
                if (item.EnumerateObject().Count() != (hasColumn ? 3 : 2)) throw new JsonException();
                var frame = new WorkspaceRunStackFrame
                {
                    File = item.GetProperty("file").GetString()!,
                    Line = item.GetProperty("line").GetUInt32()
                };
                if (hasColumn) frame.Column = column.GetUInt32();
                result.StackFrames.Items.Add(frame);
            }
        }
        return result;
    }

    private static WorkspaceRunResourceTimeline ParseTimeline(JsonElement timeline)
    {
        if (timeline.EnumerateObject().Count() != 2) throw new JsonException();
        var result = new WorkspaceRunResourceTimeline { Limited = timeline.GetProperty("limited").GetBoolean() };
        foreach (var item in timeline.GetProperty("points").EnumerateArray())
        {
            if (item.EnumerateObject().Count() != 3) throw new JsonException();
            result.Points.Add(new WorkspaceRunResourcePoint
            {
                ElapsedMs = item.GetProperty("elapsedMs").GetUInt32(),
                CpuUsageUsec = item.GetProperty("cpuUsageUsec").GetUInt64(),
                MemoryCurrentBytes = item.GetProperty("memoryCurrentBytes").GetUInt64()
            });
        }
        return result;
    }

    private static RpcException Rejected(string stderr)
    {
        foreach (var line in stderr.Split('\n', StringSplitOptions.TrimEntries))
        {
            var status = line switch
            {
                "WORKSPACE_RUN_NOT_FOUND" or "WORKSPACE_RUN_REPORT_RETIRED" => StatusCode.NotFound,
                "WORKSPACE_RUN_REQUEST_CONFLICT" or "WORKSPACE_RUN_REPORT_CONFLICT" => StatusCode.Aborted,
                "WORKSPACE_RUN_BUSY" or "WORKSPACE_STORAGE_BUSY" => StatusCode.Unavailable,
                "WORKSPACE_RUN_CAPACITY" => StatusCode.ResourceExhausted,
                "WORKSPACE_RUN_ENVIRONMENT_CHANGED" or "WORKSPACE_RUN_RUNTIME_NOT_REGISTERED" or
                    "WORKSPACE_RUN_BUDGET_MISMATCH" or
                    "WORKSPACE_RUN_WORK_IDENTITY_CHANGED" or "WORKSPACE_STORAGE_NOT_PUBLISHED" or
                    "WORKSPACE_ROOTFS_IMAGE_NOT_FOUND" or "WORKSPACE_UNPACK_FAILED" => StatusCode.FailedPrecondition,
                "WORKSPACE_RUN_INTERRUPTED" or "WORKSPACE_RUN_CLEANUP_UNCONFIRMED" or
                    "WORKSPACE_UNPACK_CLEANUP_UNCONFIRMED" or "WORKSPACE_RUN_RECEIPT_INVALID" or
                    "WORKSPACE_RUN_EXECUTION_PROOF_MISSING" or "WORKSPACE_RUN_EXECUTION_PROOF_INVALID" or
                "WORKSPACE_RUN_EXECUTION_PROOF_CHANGED" or "WORKSPACE_RUN_REPORT_CHANGED" or
                    "WORKSPACE_STORAGE_METADATA_UNSAFE" => StatusCode.DataLoss,
                _ => StatusCode.OK
            };
            if (status != StatusCode.OK) return Error(status, line);
        }
        return Error(StatusCode.Unavailable, "WORKSPACE_RUN_HELPER_UNAVAILABLE");
    }

    private static RpcException Error(StatusCode status, string code) => new(new Status(status, code));
}
