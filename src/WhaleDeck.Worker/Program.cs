using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;
using WhaleDeck.Infrastructure;
using WhaleDeck.Worker;

if (WhaleDeck.Contracts.BuildIdentity.TryPrint(args, typeof(Program).Assembly)) return 0;

if (args.Contains("--health-check", StringComparer.Ordinal))
{
    return WorkerHeartbeat.IsFresh(WorkerCycle.HeartbeatLimit) ? 0 : 1;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSerilog((services, configuration) => configuration
    .ReadFrom.Services(services)
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http.HttpClient.Xuanyuan", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(new JsonFormatter()));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddWebsitePublicationExecution(builder.Configuration);
builder.Services.AddHostedService<WebsitePublicationWorker>();
builder.Services.AddHostedService<WebsiteDeliveryRetentionWorker>();
builder.Services.AddHostedService<WebsiteExpiryWorker>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<CatalogRefreshWorker>();
builder.Services.AddHostedService<HostMetricIngestionWorker>();
builder.Services.AddHostedService<MonitoringAlertWorker>();
builder.Services.AddHostedService<NotificationRetentionWorker>();
builder.Services.AddHostedService<WorkspaceRunReportRetentionWorker>();
builder.Services.AddHostedService<WorkspaceRunWorker>();
builder.Services.AddHostedService<WorkspacePipelineWorker>();
builder.Services.AddHostedService<WorkspaceSourceWorker>();
builder.Services.AddHostedService<WorkspaceRunReportWorker>();
builder.Services.AddHostedService<WorkspaceLifecycleWorker>();
builder.Services.AddHostedService<WorkspaceArchiveWorker>();
builder.Services.AddHostedService<WorkspaceRestoreWorker>();
builder.Services.AddHostedService<WorkspaceRetirementWorker>();
builder.Services.AddHostedService<NotificationSenderWorker>();
builder.Services.AddHostedService<NotificationPrivateWorker>();
builder.Services.AddHostedService<FileUploadWorker>();
builder.Services.AddHostedService<ContainerFileUploadWorker>();
builder.Services.AddHostedService<ContainerDirectoryWorker>();
builder.Services.AddHostedService<ContainerCopyWorker>();
builder.Services.AddHostedService<ContainerPermissionWorker>();
builder.Services.AddHostedService<ContainerOwnershipWorker>();
builder.Services.AddHostedService<ContainerAclWorker>();
builder.Services.AddHostedService<ContainerRecursivePermissionWorker>();
builder.Services.AddHostedService<ContainerRecursiveOwnershipWorker>();
builder.Services.AddHostedService<ContainerRecursiveAclWorker>();
builder.Services.AddHostedService<ContainerRecursiveAclRestoreWorker>();
builder.Services.AddHostedService<ContainerRecycleWorker>();
builder.Services.AddHostedService<ContainerRecycleRestoreWorker>();
builder.Services.AddHostedService<ContainerRecyclePurgeWorker>();
builder.Services.AddHostedService<ContainerRecycleArchiveWorker>();
builder.Services.AddHostedService<ContainerRecycleArchiveRetirementWorker>();
builder.Services.AddHostedService<ContainerMoveWorker>();
builder.Services.AddHostedService<FileMutationWorker>();
builder.Services.AddHostedService<FileArchiveWorker>();
builder.Services.AddHostedService<FileTreeCopyWorker>();
builder.Services.AddHostedService<FileTreePackingWorker>();
builder.Services.AddHostedService<FileTreeUnpackingWorker>();
builder.Services.AddHostedService<FileTreeRestoringWorker>();
builder.Services.AddHostedService<FileTreeOverwriteRestoringWorker>();
builder.Services.AddHostedService<FileTreePurgingWorker>();
builder.Services.AddHostedService<FileTreeRecyclingWorker>();
builder.Services.AddHostedService<FileTreeMoveWorker>();
builder.Services.AddHostedService<FileRecoveryWorker>();

var host = builder.Build();
await host.RunAsync();
return 0;
