using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static partial class DevelopmentRunnerBinding
{
    public const uint ProtocolMinor = 64;
    public const uint ControlProtocolMinor = 65;
    public const uint ReportProtocolMinor = 66;
    public const uint ArtifactTransferProtocolMinor = 67;
    public const uint RestoreProtocolMinor = 75;
    public const uint IdeProtocolMinor = 82;
    public const uint SharedBudgetProtocolMinor = 83;
    public const uint TrxBundleProtocolMinor = 84;
    public const uint CoverageProtocolMinor = 85;
    public const uint SourceProtocolMinor = 86;
    public const uint DiagnosticsProtocolMinor = 87;
    public const uint DiagnosticLocationsProtocolMinor = 88;
    public const uint StackFramesProtocolMinor = 89;
    public const uint NodeStackFramesProtocolMinor = 90;
    public const uint DependencyLocksProtocolMinor = 91;
    public const uint PythonTestsProtocolMinor = 92;
    public const uint PythonStackFramesProtocolMinor = 93;
    public const uint ResourceTimelineProtocolMinor = 94;
    public const uint LiveResourcesProtocolMinor = 95;
    public const uint IsolatedParallelProtocolMinor = 96;
    public const uint LiveOutputProtocolMinor = 97;
    public const uint PostgresServiceProtocolMinor = 98;
    public const string Capability = "development.run";
    public const string ControlCapability = "development.run.control";
    public const string ReportCapability = "development.run.test-artifact";
    public const string ArtifactTransferCapability = "development.run.test-artifact.transfer";
    public const string RestoreCapability = "development.run.dotnet-restore";
    public const string IdeCapability = "development.run.ide";
    public const string SharedBudgetCapability = "development.run.shared-budget";
    public const string TrxBundleCapability = "development.run.trx-bundle";
    public const string CoverageCapability = "development.run.test-coverage";
    public const string SourceCapability = "development.run.source-snapshot";
    public const string DiagnosticsCapability = "development.run.diagnostics";
    public const string DiagnosticLocationsCapability = "development.run.diagnostic-locations";
    public const string StackFramesCapability = "development.run.stack-frames";
    public const string NodeStackFramesCapability = "development.run.node-stack-frames";
    public const string DependencyLocksCapability = "development.run.dependency-locks";
    public const string PythonTestsCapability = "development.run.python-tests";
    public const string PythonStackFramesCapability = "development.run.python-stack-frames";
    public const string ResourceTimelineCapability = "development.run.resource-timeline";
    public const string LiveResourcesCapability = "development.run.live-resources";
    public const string IsolatedParallelCapability = "development.run.isolated-parallel";
    public const string LiveOutputCapability = "development.run.live-output";
    public const string PostgresServiceCapability = "development.run.postgres-service";
    public const int MaximumArtifactBytes = 16 * 1024 * 1024;
    public const string Service = "/whaledeck.agent.v1.DevelopmentRunnerService/";
    public const string Start = Service + "Start";
    public const string Observe = Service + "Observe";
    public const string ReadLiveResources = Service + "ReadLiveResources";
    public const string Cancel = Service + "Cancel";
    public const string Reclaim = Service + "Reclaim";
    public const string ReadTestArtifact = Service + "ReadTestArtifact";
    public const string RetireTestArtifact = Service + "RetireTestArtifact";
    public const int ArtifactChunkBytes = 64 * 1024;
    public const int MaximumHostInputBytes = 32768;
    public const int MaximumWireBytes = MaximumHostInputBytes + 2048;
    public const int PreparationSeconds = 300;
    public const int ObserveSeconds = 20;
    public const int ControlSeconds = 48;
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions HostRequestJson = new(Json)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly string[] NodeReport =
        ["/usr/local/bin/node", "--test", "--test-reporter=junit", "--test-reporter-destination=/tmp/whaledeck-results/tests.xml"];
    private static readonly string[] DotnetReport =
        ["/usr/share/dotnet/dotnet", "test", "--results-directory", "/tmp/whaledeck-results", "--logger", "trx;LogFileName=tests.trx"];
    private static readonly string[] LegacyDotnetReport =
        ["/usr/share/dotnet/dotnet", "test", "--no-restore", "--results-directory", "/tmp/whaledeck-results", "--logger", "trx;LogFileName=tests.trx"];
    private static readonly string[] DotnetReportBundle =
        ["/usr/share/dotnet/dotnet", "test", "--results-directory", "/tmp/whaledeck-results", "--logger", "trx;LogFilePrefix=tests",
            "-maxcpucount:1", "-p:TestTfmsInParallel=false", "--disable-build-servers"];
    private static readonly string[] NodeCoverage =
        ["/usr/local/bin/node", "--test", "--experimental-test-coverage", "--test-reporter=junit",
            "--test-reporter-destination=/tmp/whaledeck-results/tests.xml", "--test-reporter=lcov",
            "--test-reporter-destination=/tmp/whaledeck-results/coverage.lcov"];
    private static readonly string[] NodeStackReporter = ["--test-reporter=spec", "--test-reporter-destination=stderr"];
    private static readonly string[] NodeReportWithStackFrames = [.. NodeReport, .. NodeStackReporter];
    private static readonly string[] NodeCoverageWithStackFrames = [.. NodeCoverage, .. NodeStackReporter];
    private static readonly string[] DotnetCoverage = [.. DotnetReportBundle, "--collect", "XPlat Code Coverage"];
    private static readonly string[] DotnetBuild = ["/usr/share/dotnet/dotnet", "build"];
    private static readonly string[] PythonReport =
        ["/usr/local/bin/python3", "-I", "-B", "-m", "pytest", "-p", "no:cacheprovider", "-o", "pythonpath=.",
            "--junitxml=/tmp/whaledeck-results/tests.xml"];
    private static readonly string[] PythonCoverage =
        [.. PythonReport, "--cov=.", "--cov-branch", "--cov-config=/dev/null",
            "--cov-report=xml:/tmp/whaledeck-results/coverage.cobertura.xml"];
    private static readonly string[] PythonReportWithStackFrames = [.. PythonReport, "--tb=native"];
    private static readonly string[] PythonCoverageWithStackFrames = [.. PythonCoverage, "--tb=native"];

    public static bool RequiresRestoreSupport(WorkspaceRunRequest request) => request.Runtime == "dotnet" &&
        (request.Argv.SequenceEqual(DotnetBuild) || request.Argv.SequenceEqual(DotnetReport) || IsTrxBundle(request) || IsCoverage(request));

    public static bool IsTrxBundle(WorkspaceRunRequest request) =>
        request.Runtime == "dotnet" && request.Argv.SequenceEqual(DotnetReportBundle);

    public static bool IsCoverage(WorkspaceRunRequest request) => request.Runtime switch
    {
        "node" => request.Argv.SequenceEqual(request.CaptureStackFrames ? NodeCoverageWithStackFrames : NodeCoverage),
        "dotnet" => request.Argv.SequenceEqual(DotnetCoverage),
        "python" => request.Argv.SequenceEqual(request.CaptureStackFrames ? PythonCoverageWithStackFrames : PythonCoverage),
        _ => false
    };

    public static bool SupportsDiagnosticLocations(CapabilitiesResponse value) => SupportsDiagnostics(value) &&
        value.ProtocolMinor >= DiagnosticLocationsProtocolMinor && value.Capabilities.Contains(DiagnosticLocationsCapability);

    public static bool SupportsStackFrames(CapabilitiesResponse value) => SupportsDiagnosticLocations(value) &&
        value.ProtocolMinor >= StackFramesProtocolMinor && value.Capabilities.Contains(StackFramesCapability);

    public static bool SupportsNodeStackFrames(CapabilitiesResponse value) => SupportsDiagnostics(value) &&
        value.ProtocolMinor >= NodeStackFramesProtocolMinor && value.Capabilities.Contains(NodeStackFramesCapability);

    public static bool SupportsPythonStackFrames(CapabilitiesResponse value) => SupportsDiagnostics(value) && SupportsPythonTests(value) &&
        value.ProtocolMinor >= PythonStackFramesProtocolMinor && value.Capabilities.Contains(PythonStackFramesCapability);

    public static bool SupportsStackFrames(CapabilitiesResponse value, string runtime) => runtime switch
    {
        "dotnet" => SupportsStackFrames(value),
        "node" => SupportsNodeStackFrames(value),
        "python" => SupportsPythonStackFrames(value),
        _ => false
    };

    public static bool SupportsDiagnostics(CapabilitiesResponse value) => IsSupported(value, Reclaim) &&
        value.ProtocolMinor >= DiagnosticsProtocolMinor && value.Capabilities.Contains(DiagnosticsCapability);

    public static bool SupportsResourceTimeline(CapabilitiesResponse value) => SupportsDiagnostics(value) &&
        value.ProtocolMinor >= ResourceTimelineProtocolMinor && value.Capabilities.Contains(ResourceTimelineCapability);

    public static bool SupportsLiveResources(CapabilitiesResponse value) => SupportsResourceTimeline(value) &&
        value.ProtocolMinor >= LiveResourcesProtocolMinor && value.Capabilities.Contains(LiveResourcesCapability);

    public static bool SupportsSource(CapabilitiesResponse value) => IsSupported(value, Reclaim) &&
        value.ProtocolMinor >= SourceProtocolMinor && value.Capabilities.Contains(SourceCapability);

    public static bool SupportsDependencyLocks(CapabilitiesResponse value) => SupportsSource(value) &&
        value.ProtocolMinor >= DependencyLocksProtocolMinor && value.Capabilities.Contains(DependencyLocksCapability);

    public static bool SupportsPythonTests(CapabilitiesResponse value) => IsSupported(value, Reclaim) &&
        value.ProtocolMinor >= PythonTestsProtocolMinor && value.Capabilities.Contains(PythonTestsCapability) &&
        value.Capabilities.Contains(ReportCapability) && value.Capabilities.Contains(ArtifactTransferCapability);

    public static bool SupportsCoverage(CapabilitiesResponse value) => SupportsTrxBundle(value) &&
        value.ProtocolMinor >= CoverageProtocolMinor && value.Capabilities.Contains(CoverageCapability);

    public static bool SupportsTrxBundle(CapabilitiesResponse value) => SupportsRestore(value) &&
        value.ProtocolMinor >= TrxBundleProtocolMinor && value.Capabilities.Contains(TrxBundleCapability) &&
        value.Capabilities.Contains(ReportCapability) &&
        value.Capabilities.Contains(ArtifactTransferCapability);

    public static bool SupportsRestore(CapabilitiesResponse value) => IsSupported(value) &&
        value.ProtocolMinor >= RestoreProtocolMinor && value.Capabilities.Contains(RestoreCapability);

    public static bool SupportsIde(CapabilitiesResponse value) => IsSupported(value) &&
        value.ProtocolMinor >= IdeProtocolMinor && value.Capabilities.Contains(IdeCapability);

    public static bool SupportsSharedBudget(CapabilitiesResponse value) => SupportsIde(value) &&
        IsSupported(value, Reclaim) && value.ProtocolMinor >= SharedBudgetProtocolMinor &&
        value.Capabilities.Contains(SharedBudgetCapability);

    public static bool SupportsPostgresService(CapabilitiesResponse value) => SupportsSharedBudget(value) &&
        value.ProtocolMinor >= PostgresServiceProtocolMinor && value.Capabilities.Contains(PostgresServiceCapability);

    public static bool SupportsLiveOutput(CapabilitiesResponse value) => SupportsLiveResources(value) && SupportsSharedBudget(value) &&
        value.ProtocolMinor >= LiveOutputProtocolMinor && value.Capabilities.Contains(LiveOutputCapability);

    public static bool SupportsIsolatedParallel(CapabilitiesResponse value) => SupportsSharedBudget(value) &&
        value.ProtocolMinor >= IsolatedParallelProtocolMinor && value.Capabilities.Contains(IsolatedParallelCapability);

    public static bool IsSupported(CapabilitiesResponse value, string method = Start) => value.ProtocolMajor == 1 &&
        value.ProtocolMinor >= ProtocolMinor && value.Capabilities.Contains(Capability) &&
        (method is Start or Observe || (method is Cancel or Reclaim &&
            value.ProtocolMinor >= ControlProtocolMinor && value.Capabilities.Contains(ControlCapability)));

    public static string Hash(WorkspaceRunRequest request) => Convert.ToHexString(SHA256.HashData(request.ToByteArray()));
    public static string Hash(WorkspaceTestArtifactRequest request) => Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static string Payload(string expires, string nonce, string method, string hash) =>
        $"whaledeck-development-run-capability-v1\n{expires}.{nonce}.{method}.{hash}";

    public static bool IsValid(WorkspaceRunRequest request)
    {
        if (request.Storage is null || !DevelopmentStorageBinding.IsValid(request.Storage) ||
            !Guid.TryParseExact(request.RunId, "N", out var id) || id == Guid.Empty || id.ToString("N") != request.RunId ||
            request.EnvironmentJson.Length is < 1 or > 4096 || request.EnvironmentJson.Any(c => !char.IsAscii(c)) ||
            request.Runtime.Length is < 1 or > 48 || !RuntimeKey().IsMatch(request.Runtime) ||
            request.CpuMillis is < 100 or > 64000 || request.MemoryMib is < 128 or > 1048576 ||
            request.DeadlineSeconds is < 1 or > 3600 || request.Argv.Count is < 1 or > 64 ||
            request.Argv.Any(arg => arg.Length > 4096 || arg.Contains('\0') || Encoding.UTF8.GetByteCount(arg) > 4096) ||
            request.Argv.Sum(arg => Encoding.UTF8.GetByteCount(arg) + 1) > 16384 ||
            request.CaptureStackFrames && !ValidStackFrameRequest(request) ||
            request.CaptureDependencyLocks && !request.CaptureSource ||
            request.CaptureResourceTimeline && !request.CaptureDiagnostics ||
            request.CaptureOutput && !request.CaptureResourceTimeline ||
            request.CaptureDiagnosticLocations && (!request.CaptureDiagnostics || request.Runtime != "dotnet") ||
            request.Runtime == "python" && ReportFormat(request) is null ||
            request.WorkspaceServices && (request.CpuMillis < 500 || request.MemoryMib < 512) ||
            request.ParallelSlot > 2 ||
            (request.CaptureSource || request.CaptureDiagnostics || request.ParallelSlot != 0 ||
                request.WorkspaceServices && request.Runtime != "code-server") && ReportFormat(request) is null &&
                !(request.Runtime == "dotnet" && request.Argv.SequenceEqual(DotnetBuild)))
            return false;
        var executable = request.Argv[0];
        return executable.StartsWith('/') && !executable.Split('/').Skip(1).Any(part => part is "" or "." or "..") &&
            Digest(request.EnvironmentJson) == request.Storage.EnvironmentSha256 &&
            Encoding.UTF8.GetByteCount(HostInput(request)) <= MaximumHostInputBytes;
    }

    private static bool ValidStackFrameRequest(WorkspaceRunRequest request) => request.CaptureDiagnostics &&
        (request.Runtime switch
        {
            "dotnet" => request.CaptureDiagnosticLocations,
            "node" or "python" => ReportFormat(request) is not null,
            _ => false
        });

    public static string HostInput(WorkspaceRunRequest request) => JsonSerializer.Serialize(new
    {
        runId = request.RunId,
        storage = new
        {
            schemaVersion = 1, rootId = request.Storage.StorageRootId, workspaceId = request.Storage.WorkspaceId,
            environmentSha256 = request.Storage.EnvironmentSha256, diskMiB = request.Storage.DiskMib
        },
        environment = request.EnvironmentJson, runtime = request.Runtime, argv = request.Argv,
        cpuMillis = request.CpuMillis, memoryMiB = request.MemoryMib, deadlineSeconds = request.DeadlineSeconds,
        captureSource = request.CaptureSource ? true : (bool?)null,
        captureDiagnostics = request.CaptureDiagnostics ? true : (bool?)null,
        captureDiagnosticLocations = request.CaptureDiagnosticLocations ? true : (bool?)null,
        captureStackFrames = request.CaptureStackFrames ? true : (bool?)null,
        captureDependencyLocks = request.CaptureDependencyLocks ? true : (bool?)null,
        captureResourceTimeline = request.CaptureResourceTimeline ? true : (bool?)null,
        parallelSlot = request.ParallelSlot != 0 ? request.ParallelSlot : (uint?)null,
        captureOutput = request.CaptureOutput ? true : (bool?)null,
        workspaceServices = request.WorkspaceServices ? true : (bool?)null
    }, HostRequestJson);

    public static string HostInput(WorkspaceTestArtifactRequest request)
    {
        using var run = JsonDocument.Parse(HostInput(request.Run));
        return JsonSerializer.Serialize(new { run = run.RootElement, requestSha256 = request.RequestSha256,
            artifactSha256 = request.ArtifactSha256, size = request.Size }, Json);
    }

    public static bool IsValid(WorkspaceTestArtifactRequest request) =>
        request.Run is not null && IsValid(request.Run) && ReportFormat(request.Run) is not null &&
        IsDigest(request.RequestSha256) && IsDigest(request.ArtifactSha256) &&
        request.Size is > 0 and <= MaximumArtifactBytes &&
        Encoding.UTF8.GetByteCount(HostInput(request)) <= MaximumHostInputBytes + 512;

    public static bool Matches(WorkspaceTestArtifactRequest request, WorkspaceTestArtifactRetirement receipt) =>
        receipt.RunId == request.Run.RunId && receipt.RequestSha256 == request.RequestSha256 &&
        receipt.ArtifactSha256 == request.ArtifactSha256 && receipt.Size == request.Size &&
        receipt.InputSha256 == Digest(HostInput(request));

    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string? ReportFormat(WorkspaceRunRequest request)
    {
        if (IsCoverage(request)) return request.Runtime == "dotnet" ? "Trx" : "JUnit";
        if (request.Runtime == "python" && request.Argv.SequenceEqual(request.CaptureStackFrames ? PythonReportWithStackFrames : PythonReport))
            return "JUnit";
        if (request.Runtime == "node" && request.Argv.SequenceEqual(
                request.CaptureStackFrames ? NodeReportWithStackFrames : NodeReport)) return "JUnit";
        if (IsTrxBundle(request) || request.Runtime == "dotnet" &&
            (request.Argv.SequenceEqual(DotnetReport) || request.Argv.SequenceEqual(LegacyDotnetReport))) return "Trx";
        return null;
    }

    public static bool Matches(WorkspaceRunRequest request, WorkspaceRunReceipt receipt) =>
        receipt.RunId == request.RunId && receipt.InputSha256 == Digest(HostInput(request)) &&
        IsDigest(receipt.RequestSha256) && MatchesReport(ReportFormat(request), receipt) &&
        (receipt.Source is null || request.CaptureSource && IsDigest(receipt.Source.Fingerprint) &&
            (request.CaptureDependencyLocks ? receipt.Source.DependencyLocks is { } locks && ValidDependencyLocks(locks)
                : receipt.Source.DependencyLocks is null) &&
            (!receipt.Source.HasChangedDuringRun || receipt.Status is "Succeeded" or "Failed" or "TimedOut")) &&
        (receipt.Diagnostics is null || request.CaptureDiagnostics &&
            receipt.Status is "Succeeded" or "Failed" or "TimedOut" &&
            DevelopmentRunDiagnosticsBinding.IsValid(receipt.Diagnostics, request.CaptureDiagnosticLocations,
                request.CaptureStackFrames, request.Runtime == "node", request.Runtime == "python", request.CaptureResourceTimeline)) &&
        (receipt.Status switch
        {
            "Succeeded" => receipt.HasRuntimeExitCode && receipt.RuntimeExitCode == 0,
            "Failed" => receipt.HasRuntimeExitCode && receipt.RuntimeExitCode is >= 1 and <= 255,
            "TimedOut" or "Cancelled" or "Interrupted" => !receipt.HasRuntimeExitCode,
            "DependencyFailed" => request.WorkspaceServices && request.Runtime != "code-server" && !receipt.HasRuntimeExitCode,
            _ => false
        });

    public static bool MatchesLiveResources(WorkspaceRunRequest request, WorkspaceRunLiveResourceReceipt receipt) =>
        request.CaptureResourceTimeline && receipt.RunId == request.RunId &&
        receipt.InputSha256 == Digest(HostInput(request)) && IsDigest(receipt.RequestSha256) &&
        (receipt.ResourceTimeline is not { } timeline ||
         timeline.Points.Count > 0 && DevelopmentRunDiagnosticsBinding.ValidTimeline(timeline)) &&
        (receipt.OutputLog is null || request.CaptureOutput && DevelopmentRunOutputBinding.IsValid(receipt.OutputLog));

    private static bool ValidDependencyLocks(WorkspaceRunDependencyLocks locks)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        return locks.Files.Count <= 8 && locks.Files.All(file => IsDigest(file.Sha256) &&
            Encoding.UTF8.GetByteCount(file.File) <= 128 && DevelopmentRunDiagnosticsBinding.SafeRelativePath(file.File) &&
            paths.Add(file.File) &&
            file.File[(file.File.LastIndexOf('/') + 1)..] is "package-lock.json" or "npm-shrinkwrap.json" or
                "pnpm-lock.yaml" or "yarn.lock" or "bun.lock" or "bun.lockb" or "packages.lock.json" or
                "uv.lock" or "poetry.lock" or "pdm.lock" or "Pipfile.lock" or "requirements.lock");
    }

    private static bool MatchesReport(string? format, WorkspaceRunReceipt receipt)
    {
        var report = receipt.TestReport;
        if (format is null) return report is null;
        if (report is null || report.Format != format) return false;
        var completed = receipt.Status is "Succeeded" or "Failed";
        return report.State == "Present"
            ? completed && report.Size is > 0 and <= MaximumArtifactBytes && IsDigest(report.Sha256)
            : report.Size == 0 && report.Sha256.Length == 0 &&
                (report.State == "Unavailable" || (completed && report.State is "Missing" or "Rejected" or "TooLarge"));
    }

    private static bool IsDigest(string value) =>
        value.Length == 64 && value.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeKey();
}
