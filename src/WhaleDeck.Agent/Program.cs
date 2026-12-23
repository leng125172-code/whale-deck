using Microsoft.AspNetCore.Server.Kestrel.Core;
using Serilog;
using Serilog.Formatting.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Contracts;

if (WhaleDeck.Contracts.BuildIdentity.TryPrint(args, typeof(Program).Assembly)) return;
if (args.Length > 0 && args[0] == "--site-runtime-maintenance")
{
    if (!OperatingSystem.IsLinux())
    {
        Console.WriteLine("{\"Succeeded\":false,\"Code\":\"SITE_MAINTENANCE_LINUX_REQUIRED\"}");
        Environment.ExitCode = 1;
        return;
    }
    Environment.ExitCode = await WebsiteRuntimeMaintenance.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(new JsonFormatter()));

var socketPath = builder.Configuration["Agent:SocketPath"] ?? "/run/whaledeck/agent.sock";
var socketDirectory = Path.GetDirectoryName(socketPath)
    ?? throw new InvalidOperationException("Agent socket path must have a parent directory.");
Directory.CreateDirectory(socketDirectory);
if (File.Exists(socketPath))
{
    File.Delete(socketPath);
}

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenUnixSocket(socketPath, listen => listen.Protocols = HttpProtocols.Http2);
});

var grpc = builder.Services.AddGrpc(options =>
{
    options.Interceptors.Add<CapabilityInterceptor>();
    options.Interceptors.Add<AgentErrorInterceptor>();
}).AddServiceOptions<DevelopmentSourceGrpcService>(options => options.MaxReceiveMessageSize = DevelopmentSourceBinding.ChunkBytes + 16)
    .AddServiceOptions<DevelopmentGitGrpcService>(options => options.MaxReceiveMessageSize = DevelopmentGitBinding.MaximumHeaderBytes)
    .AddServiceOptions<DevelopmentRetirementGrpcService>(options =>
    {
        options.MaxReceiveMessageSize = DevelopmentRetirementBinding.MaximumRequestBytes;
        options.MaxSendMessageSize = DevelopmentRetirementBinding.MaximumReceiptBytes;
    })
    .AddServiceOptions<ReleaseAuditScanGrpcService>(options =>
    {
        options.MaxReceiveMessageSize = ReleaseAuditScanBinding.MaximumWireBytes;
        options.MaxSendMessageSize = ReleaseAuditScanBinding.MaximumWireBytes;
    })
    .AddServiceOptions<DevelopmentRestoreGrpcService>(options =>
    {
        options.MaxReceiveMessageSize = DevelopmentRestoreBinding.MaximumRequestBytes;
        options.MaxSendMessageSize = DevelopmentRestoreBinding.MaximumReplyBytes;
    })
    .AddServiceOptions<DevelopmentArchiveGrpcService>(options =>
    {
        options.MaxReceiveMessageSize = DevelopmentArchiveBinding.MaximumRequestBytes;
        options.MaxSendMessageSize = DevelopmentArchiveBinding.MaximumReceiptBytes;
    });
if (OperatingSystem.IsLinux()) grpc.AddServiceOptions<WebsitePublicationGrpcService>(options =>
{
    options.MaxReceiveMessageSize = WebsiteCertificateStageBinding.MaximumRequestBytes;
    options.MaxSendMessageSize = WebsitePublicationBinding.MaximumReplyBytes;
});
builder.Services.AddSingleton<CapabilityValidator>();
builder.Services.AddSingleton<PeerCredentialPolicy>();
builder.Services.AddSingleton<DockerBuildCache>();
builder.Services.AddSingleton<DockerStorageUsage>();
builder.Services.AddSingleton<DockerEngine>();
builder.Services.AddSingleton<IContainerUsageSource>(services => services.GetRequiredService<DockerEngine>());
builder.Services.AddSingleton<ContainerUsageStore>();
builder.Services.AddHostedService<ContainerUsageSampler>();
builder.Services.AddSingleton<DockerEventBuffer>();
builder.Services.AddSingleton<OperationStore>();
builder.Services.AddSingleton<OperationCoordinator>();
builder.Services.AddSingleton<BoundedProcessRunner>();
builder.Services.AddSingleton<HostTerminalRunner>();
builder.Services.AddSingleton<FileTransferRunner>();
builder.Services.AddSingleton<ManagedActionExecutor>();
builder.Services.AddSingleton<PlanStore>();
builder.Services.AddSingleton<ManagedResourcePlanner>();
builder.Services.AddSingleton<ComposeProjectManager>();
builder.Services.AddSingleton<ApplicationConfigurationManager>();
builder.Services.AddSingleton<ApplicationBackupManager>();
builder.Services.AddHostedService<ApplicationBackupRecoveryService>();
builder.Services.AddSingleton<HostReader>();
builder.Services.AddHostedService<HostMetricCollector>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IHostProcessSource, HostProcessSource>();
builder.Services.AddSingleton<HostProcessStore>();
builder.Services.AddHostedService<HostProcessSampler>();
builder.Services.AddSingleton<ResourceRegistry>();
builder.Services.AddHostedService<SocketPermissionService>();
builder.Services.AddHostedService<DockerEventCollector>();

WebsiteRuntimeRegistration? websiteRegistration = null;
var websiteRegistrationInvalid = false;
if (OperatingSystem.IsLinux())
{
    try { websiteRegistration = WebsiteRuntimeRegistration.Load(builder.Configuration); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
    { websiteRegistrationInvalid = true; }
    if (websiteRegistration is not null)
    {
        builder.Services.AddSingleton(_ => websiteRegistration);
        builder.Services.AddSingleton<WebsiteRuntimeService>();
        builder.Services.AddSingleton<IWebsitePublicationHostResolver>(services => OperatingSystem.IsLinux()
            ? services.GetRequiredService<WebsiteRuntimeService>() : throw new PlatformNotSupportedException());
        builder.Services.AddHostedService(services => OperatingSystem.IsLinux()
            ? services.GetRequiredService<WebsiteRuntimeService>() : throw new PlatformNotSupportedException());
    }
}

var app = builder.Build();
if (websiteRegistrationInvalid) Log.Warning("Website registration is unavailable with code WEBSITE_RUNTIME_REGISTRATION_INVALID");
app.UseMiddleware<PeerCredentialGuard>();
app.MapGrpcService<AgentGrpcService>();
if (OperatingSystem.IsLinux() && websiteRegistration is not null) app.MapGrpcService<WebsitePublicationGrpcService>();
app.MapGrpcService<DevelopmentStorageGrpcService>();
app.MapGrpcService<DevelopmentLifecycleGrpcService>();
app.MapGrpcService<DevelopmentArchiveGrpcService>();
app.MapGrpcService<DevelopmentRestoreGrpcService>();
app.MapGrpcService<ReleaseAuditScanGrpcService>();
app.MapGrpcService<DevelopmentRetirementGrpcService>();
app.MapGrpcService<DevelopmentRunnerGrpcService>();
app.MapGrpcService<DevelopmentSourceGrpcService>();
app.MapGrpcService<DevelopmentGitGrpcService>();
app.MapGrpcService<HostGrpcService>();
app.MapGrpcService<DockerGrpcService>();
app.MapGrpcService<OperationGrpcService>();
app.MapGrpcService<ManagedResourceGrpcService>();
app.MapGrpcService<NotificationConfigurationGrpcService>();
app.MapGrpcService<HostTerminalGrpcService>();
app.MapGrpcService<ContainerTerminalGrpcService>();
app.MapGrpcService<ContainerFileGrpcService>();
app.MapGrpcService<ContainerFileWriteGrpcService>();
app.MapGrpcService<ContainerDirectoryGrpcService>();
app.MapGrpcService<ContainerRecursivePermissionGrpcService>();
app.MapGrpcService<ContainerRecursiveOwnershipGrpcService>();
app.MapGrpcService<ContainerRecursiveAclGrpcService>();
app.MapGrpcService<ContainerRecursiveAclRestoreGrpcService>();
app.MapGrpcService<ContainerPermissionGrpcService>();
app.MapGrpcService<ContainerRecycleGrpcService>();
app.MapGrpcService<ContainerRecycleRestoreGrpcService>();
app.MapGrpcService<ContainerRecyclePurgeGrpcService>();
app.MapGrpcService<ContainerRecycleArchiveGrpcService>();
app.MapGrpcService<ContainerOwnershipGrpcService>();
app.MapGrpcService<ContainerAclGrpcService>();
app.MapGrpcService<ContainerAclHistoryGrpcService>();
app.MapGrpcService<ContainerRecursiveAclHistoryGrpcService>();
app.MapGrpcService<ContainerCopyGrpcService>();
app.MapGrpcService<ContainerMoveGrpcService>();
app.MapGrpcService<ContainerHistoryGrpcService>();
app.MapGrpcService<FileTransferGrpcService>();
app.MapGrpcService<FileOperationGrpcService>();
app.MapGrpcService<FileArchiveGrpcService>();
app.MapGrpcService<FileTreeCopyGrpcService>();
app.MapGrpcService<FileTreeMoveGrpcService>();
app.MapGrpcService<FileTreePackingGrpcService>();
app.MapGrpcService<ApplicationBackupExportGrpcService>();
app.MapGrpcService<FileTreeUnpackingGrpcService>();
app.MapGrpcService<FileTreeRecyclingGrpcService>();
app.MapGrpcService<FileTreeRestoringGrpcService>();
app.MapGrpcService<FileTreeOverwriteRestoringGrpcService>();
app.MapGrpcService<FileTreePurgingGrpcService>();
await app.RunAsync();
