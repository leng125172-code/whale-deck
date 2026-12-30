using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class AgentGrpcService(DockerEngine docker, IWebsitePublicationHostResolver? sites = null) : AgentService.AgentServiceBase
{
    public override async Task<CapabilitiesResponse> GetCapabilities(Empty request, ServerCallContext context)
    {
        var response = new CapabilitiesResponse
        {
            AgentVersion = typeof(AgentGrpcService).Assembly.GetName().Version?.ToString() ?? "0.1.0",
            ProtocolMajor = 1,
            ProtocolMinor = ReleaseAuditScanBinding.ProtocolMinor,
            OperatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription
        };
        response.Capabilities.AddRange([
            DevelopmentStorageBinding.Capability,
            DevelopmentStorageBinding.AttestationCapability,
            DevelopmentRunnerBinding.Capability,
            DevelopmentRunnerBinding.ControlCapability,
            DevelopmentRunnerBinding.ReportCapability,
            DevelopmentRunnerBinding.ArtifactTransferCapability,
            DevelopmentRunnerBinding.RestoreCapability,
            DevelopmentRunnerBinding.IdeCapability,
            DevelopmentRunnerBinding.SharedBudgetCapability,
            DevelopmentRunnerBinding.TrxBundleCapability,
            DevelopmentRunnerBinding.CoverageCapability,
            DevelopmentRunnerBinding.SourceCapability,
            DevelopmentRunnerBinding.DiagnosticsCapability,
            DevelopmentRunnerBinding.DiagnosticLocationsCapability,
            DevelopmentRunnerBinding.StackFramesCapability,
            DevelopmentRunnerBinding.NodeStackFramesCapability,
            DevelopmentRunnerBinding.DependencyLocksCapability,
            DevelopmentRunnerBinding.PythonTestsCapability,
            DevelopmentRunnerBinding.PythonStackFramesCapability,
            DevelopmentRunnerBinding.ResourceTimelineCapability,
            DevelopmentRunnerBinding.LiveResourcesCapability,
            DevelopmentRunnerBinding.IsolatedParallelCapability,
            DevelopmentRunnerBinding.LiveOutputCapability,
            DevelopmentRunnerBinding.PostgresServiceCapability,
            DevelopmentLifecycleBinding.Capability,
            DevelopmentArchiveBinding.Capability, DevelopmentRestoreBinding.Capability, DevelopmentRestoreBinding.CommandCapability,
            DevelopmentRestoreBinding.CleanupCapability,
            ReleaseAuditScanBinding.Capability,
            DevelopmentRetirementBinding.Capability,
            DevelopmentSourceBinding.Capability,
            DevelopmentSourceBinding.UpdateCapability,
            DevelopmentSourceBinding.PreviousCapability,
            DevelopmentSourceBinding.DiffCapability,
            DevelopmentSourceBinding.TextDiffCapability,
            DevelopmentSourceBinding.MergePreviewCapability,
            DevelopmentSourceBinding.MergePublishCapability,
            DevelopmentGitBinding.Capability,
            "docker.files.copy-intents",
            "docker.files.recycle",
            "docker.files.recycle.restore",
            "docker.files.recycle.purge",
            "docker.files.recycle.archive",
            "docker.files.move-intents",
            "docker.files.recursive-permission-intents",
            "docker.files.recursive-ownership-intents",
            "docker.files.recursive-acl-intents",
            "docker.files.recursive-acl-restore-intents",
            "docker.files.recursive-acl-history",
            "docker.files.permission-intents", "docker.files.ownership-intents", "docker.files.acl-intents", "docker.files.acl-history",
            "docker.files.directory-intents",
            "docker.files.restore-attributes",
            "docker.files.history",
            "docker.files.history-source",
            "files.registered-streams",
            "files.staged-publication",
            "files.registered-mutations",
            "files.mutation-tombstones",
            "files.bounded-browser",
            "files.utf8-content-search",
            "files.hdd-versions",
            "files.archive-intents",
            "files.tree-copy-intents",
            "files.tree-move-intents",
            "files.tree-pack-intents",
            ApplicationBackupExportBinding.Capability,
            "files.tree-pack-download",
            "files.tree-unpack-intents",
            "files.tree-trash-intents",
            "files.tree-restore-intents",
            "files.tree-overwrite-restore-intents",
            "files.tree-overwrite-restore-content-proof",
            "files.tree-purge-intents",
            "host.terminal.pty",
            "docker.terminal.exec",
            "docker.files.read",
            "docker.files.bound-uploads",
            "docker.files.upload-cancel-fence",
            "docker.files.upload-recovery-seal",
            "notifications.private-configuration",
            "docker.usage",
            "host.load-average",
            "host.metrics.replay",
            "docker.relationships",
            "applications.configuration",
            "applications.backups",
            "applications.backup-retention",
            "backups.capacity",
            "host.read", "host.addresses", "host.metrics", "host.disk-io", "host.processes", "docker.read", "docker.container-summary", "docker.lifecycle", "docker.resource-management", "docker.image-metadata", "docker.logs", "docker.stats", "docker.events",
            "database.registered", "backup.registered", "compose.registered", "compose.projects", "managed.plan",
            "systemd.registered", "config-repository.registered", "maintenance.registered"
        ]);
        // File clients only need static protocol features. Probing the web
        // runtime here would make file access depend on a separate service.
        if (context is not null && context.RequestHeaders.GetValue("x-whaledeck-capability-scope") == "files")
        {
            for (var index = response.Capabilities.Count - 1; index >= 0; index--)
                if (!response.Capabilities[index].StartsWith("files.", StringComparison.Ordinal))
                    response.Capabilities.RemoveAt(index);
            return response;
        }
        if (context is not null && OperatingSystem.IsLinux() && sites?.CurrentHost is { } host && await host.IsReadyAsync(context.CancellationToken))
        {
            response.ProtocolMinor = WebsitePublicationBinding.HttpsRedirectProtocolMinor;
            response.Capabilities.Add(WebsitePublicationBinding.HttpsRedirectCapability);
            response.Capabilities.Add(WebsitePublicationBinding.TransferLimitsCapability);
            response.Capabilities.Add(WebsiteHomepageBinding.Capability);
            response.Capabilities.Add(WebsiteTrafficBinding.Capability);
            response.Capabilities.Add(WebsiteHttp01Binding.Capability);
            response.Capabilities.Add(WebsitePublicationBinding.Capability);
            response.Capabilities.Add(WebsiteCertificateStageBinding.Capability);
            response.Capabilities.Add(WebsiteTlsPublicationBinding.Capability);
        }
        return response;
    }

    public override async Task<HealthResponse> GetHealth(Empty request, ServerCallContext context) =>
        await BuildHealth(context.CancellationToken);

    public override async Task WatchHealth(Empty request, IServerStreamWriter<HealthResponse> responseStream, ServerCallContext context)
    {
        while (!context.CancellationToken.IsCancellationRequested)
        {
            await responseStream.WriteAsync(await BuildHealth(context.CancellationToken));
            await Task.Delay(TimeSpan.FromSeconds(15), context.CancellationToken);
        }
    }

    private async Task<HealthResponse> BuildHealth(CancellationToken cancellationToken)
    {
        var dockerAvailable = await docker.IsAvailableAsync(cancellationToken);
        return new HealthResponse
        {
            Healthy = dockerAvailable,
            DockerAvailable = dockerAvailable,
            SystemdAvailable = Directory.Exists("/run/systemd/system"),
            Status = dockerAvailable ? "Ready" : "DockerUnavailable",
            ObservedAtUtc = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
        };
    }
}
