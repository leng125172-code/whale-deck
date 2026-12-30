using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Security;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Ai;
using WhaleDeck.Infrastructure.Catalog;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Notifications;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Infrastructure.Secrets;

namespace WhaleDeck.Infrastructure;

public static class DependencyInjection
{
    // Management lives in the BFF with its persistent data-protection key ring.
    public static IServiceCollection AddAiProviderManagement(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new AiProviderPolicy(configuration["AiProviders:EditOwnGroupIds"], configuration["AiProviders:LocalConnectionGroupIds"]));
        services.AddSingleton<IAiCredentialProtector, AiCredentialProtector>();
        services.AddScoped<IAiProviderRepository, AiProviderRepository>();
        services.AddScoped<AiProviderRegistryService>();
        return services;
    }
    public static IHttpClientBuilder AddCatalogTagClient(this IServiceCollection services) =>
        services.AddHttpClient("DockerHubTags", client =>
        {
            client.BaseAddress = new Uri("https://hub.docker.com/");
            client.Timeout = TimeSpan.FromSeconds(12);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WhaleDeck/0.1");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("WhaleDeck")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:WhaleDeck is required. Supply it through a secret-backed environment variable.");

        services.AddDbContextPool<PlatformDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(3)));

        var valkeyEndpoint = configuration["Valkey:Endpoint"];
        if (string.IsNullOrWhiteSpace(valkeyEndpoint))
        {
            services.AddDistributedMemoryCache();
            services.AddSingleton<IOneTimeSecretStore, MemoryOneTimeSecretStore>();
            services.AddSingleton<IBffSessionStorage, MemoryBffSessionStorage>();
        }
        else
        {
            var user = configuration["Valkey:User"];
            var password = configuration["Valkey:Password"];
            services.AddStackExchangeRedisCache(options =>
            {
                options.InstanceName = "whaledeck:";
                options.Configuration = $"{valkeyEndpoint},user={user},password={password},abortConnect=false";
            });
            services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(new ConfigurationOptions
            {
                EndPoints = { valkeyEndpoint },
                User = user,
                Password = password,
                AbortOnConnectFail = false
            }));
            services.AddSingleton<IOneTimeSecretStore, ValkeyOneTimeSecretStore>();
            services.AddSingleton<IBffSessionStorage, ValkeyBffSessionStorage>();
        }
        services.AddSingleton<ILoginSessionRegistry>(provider => provider.GetRequiredService<IBffSessionStorage>());

        services.AddHttpClient("Authentik", client =>
        {
            client.BaseAddress = new Uri(configuration["Authentication:Authentik:ApiBaseUrl"] ?? "http://authentik:9000/api/v3/");
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddHttpClient("Xuanyuan", client =>
        {
            client.BaseAddress = new Uri(configuration["Catalog:Xuanyuan:BaseUrl"] ?? "https://xuanyuan.cloud/");
            client.Timeout = TimeSpan.FromSeconds(20);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WhaleDeck/0.1 (+internal-workstation)");
        });
        services.AddCatalogTagClient();
        services.AddHttpClient("ServiceHealth", client => client.Timeout = TimeSpan.FromSeconds(5));

        services.AddScoped<IPortalRepository, PortalRepository>();
        services.AddScoped<IJobRepository, JobRepository>();
        services.AddScoped<ITerminalSessionRepository, TerminalSessionRepository>();
        services.AddScoped<IFileUploadRepository, FileUploadRepository>();
        services.AddSingleton<IFilePlanProtector, FilePlanProtector>();
        services.AddSingleton<IContainerFileUploadProtector, FilePlanProtector>();
        services.AddSingleton<IContainerFileRestoreProtector, FilePlanProtector>();
        services.AddScoped<IContainerFileHistoryRepository, ContainerFileHistoryRepository>();
        services.AddScoped<ContainerFileHistoryService>();
        services.AddScoped<ContainerAclHistoryService>();
        services.AddScoped<ContainerRecursiveAclHistoryService>();
        services.AddScoped<IContainerRecursiveAclHistoryAudit, ContainerRecursiveAclHistoryAudit>();
        services.AddScoped<ContainerFileRestoreService>();
        services.AddSingleton<IFileGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileManagementService>();
        services.AddScoped<ContainerFileReadService>();
        services.AddScoped<IContainerFileUploadRepository, ContainerFileUploadRepository>();
        services.AddScoped<ContainerFileUploadService>();
        services.AddScoped<ContainerFileUploadDispatcher>();
        services.AddSingleton<IContainerDirectoryProtector, FilePlanProtector>();
        services.AddScoped<IContainerDirectoryRepository, ContainerDirectoryRepository>();
        services.AddScoped<ContainerDirectoryWorkflowService>();
        services.AddScoped<ContainerDirectoryDispatcher>();
        services.AddSingleton<IContainerCopyProtector, FilePlanProtector>();
        services.AddScoped<IContainerCopyRepository, ContainerCopyRepository>();
        services.AddScoped<ContainerCopyWorkflowService>();
        services.AddScoped<ContainerCopyDispatcher>();
        services.AddSingleton<IContainerPermissionProtector, FilePlanProtector>();
        services.AddScoped<IContainerPermissionRepository, ContainerPermissionRepository>();
        services.AddScoped<ContainerPermissionWorkflowService>();
        services.AddScoped<ContainerPermissionDispatcher>();
        services.AddSingleton<IContainerRecursivePermissionProtector, FilePlanProtector>();
        services.AddSingleton<IContainerRecursiveAclProtector, FilePlanProtector>();
        services.AddSingleton<IContainerRecursiveAclRestoreProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecursiveAclRestoreRepository, ContainerRecursiveAclRestoreRepository>();
        services.AddScoped<ContainerRecursiveAclRestoreWorkflowService>();
        services.AddScoped<ContainerRecursiveAclRestoreDispatcher>();
        services.AddSingleton<IContainerRecyclePurgeProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecyclePurgeRepository, ContainerRecyclePurgeRepository>();
        services.AddScoped<ContainerRecyclePurgeSourceResolver>();
        services.AddScoped<IContainerRecyclePurgeSourceCatalog, ContainerRecyclePurgeSourceCatalog>();
        services.AddScoped<ContainerRecyclePurgeSourcesService>();
        services.AddScoped<ContainerRecyclePurgeWorkflowService>();
        services.AddScoped<ContainerRecyclePurgeDispatcher>();
        services.AddSingleton<IContainerRecycleArchiveProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecycleArchiveRepository, ContainerRecycleArchiveRepository>();
        services.AddScoped<ContainerRecycleArchiveSourceResolver>();
        services.AddScoped<IContainerRecycleArchiveSourceCatalog, ContainerRecycleArchiveSourceCatalog>();
        services.AddScoped<ContainerRecycleArchiveSourcesService>();
        services.AddScoped<ContainerRecycleArchiveWorkflowService>();
        services.AddScoped<ContainerRecycleArchiveDispatcher>();
        services.AddSingleton<IContainerRecycleArchiveRetirementProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecycleArchiveRetirementRepository, ContainerRecycleArchiveRetirementRepository>();
        services.AddSingleton<IContainerRecycleArchiveRetirementSourceProtector>(provider => provider.GetRequiredService<IContainerRecycleArchiveRetirementProtector>());
        services.AddScoped<ContainerRecycleArchiveRetirementSourceResolver>();
        services.AddScoped<ContainerRecycleArchiveRetirementWorkflowService>();
        services.AddScoped<ContainerRecycleArchiveRetirementDispatcher>();
        services.AddSingleton<IContainerRecycleRestoreProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecycleRestoreRepository, ContainerRecycleRestoreRepository>();
        services.AddScoped<ContainerRecycleRestoreSourceResolver>();
        services.AddScoped<IContainerRecycleRestoreSourceCatalog, ContainerRecycleRestoreSourceCatalog>();
        services.AddScoped<ContainerRecycleRestoreSourcesService>();
        services.AddScoped<ContainerRecycleRestoreWorkflowService>();
        services.AddScoped<ContainerRecycleRestoreDispatcher>();
        services.AddSingleton<IContainerRecycleProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecycleRepository, ContainerRecycleRepository>();
        services.AddScoped<ContainerRecycleWorkflowService>();
        services.AddScoped<ContainerRecycleDispatcher>();
        services.AddScoped<IContainerRecursiveAclRepository, ContainerRecursiveAclRepository>();
        services.AddScoped<ContainerRecursiveAclWorkflowService>();
        services.AddScoped<ContainerRecursiveAclDispatcher>();
        services.AddSingleton<IContainerRecursiveOwnershipProtector, FilePlanProtector>();
        services.AddScoped<IContainerRecursiveOwnershipRepository, ContainerRecursiveOwnershipRepository>();
        services.AddScoped<ContainerRecursiveOwnershipWorkflowService>();
        services.AddScoped<ContainerRecursiveOwnershipDispatcher>();
        services.AddScoped<IContainerRecursivePermissionRepository, ContainerRecursivePermissionRepository>();
        services.AddScoped<ContainerRecursivePermissionWorkflowService>();
        services.AddScoped<ContainerRecursivePermissionDispatcher>();
        services.AddSingleton<IContainerOwnershipProtector, FilePlanProtector>();
        services.AddSingleton<IContainerAclProtector, FilePlanProtector>();
        services.AddScoped<IContainerAclRepository, ContainerAclRepository>();
        services.AddScoped<ContainerAclWorkflowService>();
        services.AddScoped<ContainerAclDispatcher>();
        services.AddScoped<IContainerOwnershipRepository, ContainerOwnershipRepository>();
        services.AddScoped<ContainerOwnershipWorkflowService>();
        services.AddScoped<ContainerOwnershipDispatcher>();
        services.AddSingleton<IContainerMoveProtector, FilePlanProtector>();
        services.AddScoped<IContainerMoveRepository, ContainerMoveRepository>();
        services.AddScoped<ContainerMoveWorkflowService>();
        services.AddScoped<ContainerMoveDispatcher>();
        services.AddScoped<IContainerFileReadAudit, ContainerFileReadAudit>();
        services.AddSingleton<IFileBrowserGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileBrowserService>();
        services.AddScoped<FileTextService>();
        services.AddScoped<FileUploadDispatcher>();
        services.AddScoped<IFileMutationRepository, FileMutationRepository>();
        services.AddSingleton<IFileMutationProtector, FilePlanProtector>();
        services.AddSingleton<IFileMutationGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IFileArchiveProtector, FilePlanProtector>();
        services.AddSingleton<IFileArchiveGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileArchiveRepository>();
        services.AddScoped<IFileArchiveRepository>(provider => provider.GetRequiredService<FileArchiveRepository>());
        services.AddScoped<FileArchiveService>();
        services.AddScoped<FileArchiveDispatcher>();
        services.AddSingleton<IFileTreeCopyProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreeCopyGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IFileTreeCopyRepository, FileTreeCopyRepository>();
        services.AddScoped<FileTreeCopyService>();
        services.AddScoped<FileTreeCopyDispatcher>();
        services.AddSingleton<IFileTreePackingProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreePackingGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IFileTreePackingRepository, FileTreePackingRepository>();
        services.AddScoped<FileTreePackingService>();
        services.AddSingleton<IApplicationBackupExportGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IApplicationBackupExportRepository, ApplicationBackupExportRepository>();
        services.AddScoped<ApplicationBackupDownload>();
        services.AddScoped<FileTreePackingDispatcher>();
        services.AddSingleton<IFileTreeUnpackingProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreeUnpackingGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IFileTreeUnpackingRepository, FileTreeUnpackingRepository>();
        services.AddScoped<FileTreeUnpackingService>();
        services.AddScoped<FileTreeUnpackingDispatcher>();
        services.AddSingleton<IFileTreeRestoringProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreeOverwriteRestoringProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreeOverwriteRestoringGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IFileTreeRestoringGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IFileTreeRestoringRepository, FileTreeRestoringRepository>();
        services.AddScoped<FileTreeRestoringService>();
        services.AddScoped<FileTreeRestoringDispatcher>();
        services.AddScoped<FileTreeOverwriteRestoringRepository>();
        services.AddScoped<IFileTreeOverwriteRestoringRepository>(provider => provider.GetRequiredService<FileTreeOverwriteRestoringRepository>());
        services.AddScoped<FileTreeOverwriteRestoringService>();
        services.AddScoped<FileTreeOverwriteRestoringDispatcher>();
        services.AddSingleton<IFileTreeRecyclingProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreePurgingProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreePurgingGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileTreePurgingRepository>();
        services.AddScoped<IFileTreePurgingRepository>(provider => provider.GetRequiredService<FileTreePurgingRepository>());
        services.AddScoped<FileTreePurgingService>();
        services.AddScoped<FileTreePurgingDispatcher>();
        services.AddSingleton<IFileTreeRecyclingGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileTreeRecyclingRepository>();
        services.AddScoped<IFileTreeRecyclingRepository>(provider => provider.GetRequiredService<FileTreeRecyclingRepository>());
        services.AddScoped<FileTreeRecyclingService>();
        services.AddScoped<FileTreeRecyclingDispatcher>();
        services.AddSingleton<IFileTreeMoveProtector, FilePlanProtector>();
        services.AddSingleton<IFileTreeMoveGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IFileTreeMoveRepository, FileTreeMoveRepository>();
        services.AddScoped<FileTreeMoveService>();
        services.AddScoped<FileTreeMoveDispatcher>();
        services.AddSingleton<IFileRecoveryProtector, FilePlanProtector>();
        services.AddScoped<IFileRecoveryInventory, FileRecoveryInventory>();
        services.AddScoped<FileRecoveryInventoryService>();
        services.AddSingleton<FileRecoveryMaterial>();
        services.AddScoped<FileRecoverySources>();
        services.AddScoped<IFileRecoveryRepository, FileRecoveryRepository>();
        services.AddSingleton<IFileRecoveryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<FileRecoveryService>();
        services.AddScoped<FileRecoveryDispatcher>();
        services.AddScoped<FileMutationService>();
        services.AddScoped<FileMutationDispatcher>();
        services.AddSingleton<ITerminalGrantSigner, TerminalGrantSigner>();
        services.AddScoped<TerminalSessionService>();
        services.AddScoped<IGovernanceRepository, GovernanceRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationManagementRepository, NotificationManagementRepository>();
        services.AddScoped<NotificationManagementService>();
        services.AddScoped<INotificationPrivateRepository, NotificationPrivateRepository>();
        services.AddSingleton<INotificationPrivateInputStore, NotificationPrivateInputStore>();
        services.AddSingleton<INotificationPrivateProtector, NotificationPrivateProtector>();
        services.AddSingleton<INotificationPrivateValidator, NotificationPrivateValidator>();
        services.AddScoped<NotificationPrivateWorkflow>();
        services.AddScoped<NotificationPrivateDispatcher>();
        services.AddScoped<INotificationDispatchRepository, NotificationDispatchStore>();
        services.AddScoped<IWorkspaceRunReportStore, WorkspaceRunReportRepository>();
        services.AddScoped<IWorkspaceCollectedReportStore, WorkspaceRunReportRepository>();
        services.AddScoped<IWorkspaceRunReportReadAudit, WorkspaceRunReportReadAudit>();
        services.AddScoped<IReleaseAuditReadAudit, ReleaseAuditReadAudit>();
        services.AddScoped<WorkspaceRunReportDownloads>();
        services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
        services.AddScoped<WorkspaceReportAuthorization>();
        services.AddScoped<WorkspaceReportGrantManagement>();
        var workspacePolicy = configuration.GetSection("DevelopmentWorkspaces").Get<WorkspaceRegistrationPolicy>() ?? new();
        DevelopmentWorkspaces.ValidatePolicy(workspacePolicy);
        services.AddSingleton(workspacePolicy);
        services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
        services.AddScoped<DevelopmentWorkspaces>();
        services.AddScoped<WorkspaceStorageAllocation>();
        services.AddScoped<WorkspaceLifecycle>();
        services.AddScoped<WorkspaceLifecycleDispatcher>();
        services.AddScoped<IWorkspaceLifecycleStore, WorkspaceLifecycleRepository>();
        services.AddScoped<WorkspaceRetirements>();
        services.AddScoped<WorkspaceRetirementDispatcher>();
        services.AddScoped<IWorkspaceRetirementStore, WorkspaceRetirementRepository>();
        services.AddScoped<WorkspaceArchives>();
        services.AddScoped<WorkspaceRestores>();
        services.AddScoped<IWorkspaceRestoreAccess>(provider => provider.GetRequiredService<WorkspaceArchives>());
        services.AddScoped<WorkspaceRestoreDispatcher>();
        services.AddScoped<WorkspaceRestoreProcessor>();
        services.AddScoped<WorkspaceArchiveDispatcher>();
        services.AddScoped<IWorkspaceArchiveStore, WorkspaceArchiveRepository>();
        services.AddScoped<IWorkspaceRestoreStore, WorkspaceRestoreRepository>();
        services.AddScoped<WorkspaceRuns>();
        services.AddScoped<WorkspaceSessions>();
        services.AddScoped<IWorkspaceSessionStore, WorkspaceSessionRepository>();
        services.AddScoped<WorkspaceRunDispatcher>();
        services.AddScoped<WorkspacePipelines>();
        services.AddScoped<IWorkspacePipelineStore, WorkspacePipelineRepository>();
        services.AddScoped<WorkspaceSources>();
        services.AddScoped<WorkspaceSourceDownloads>();
        services.AddScoped<WorkspaceSourceDiffs>();
        services.AddScoped<WorkspaceSourceDispatcher>();
        services.AddScoped<IWorkspaceSourceStore, WorkspaceSourceRepository>();
        services.AddSingleton<WorkspaceSourceProtector>();
        services.AddScoped<IWorkspaceRunStore, WorkspaceRunRepository>();
        services.AddScoped<IWorkspaceRunReportWork, WorkspaceRunRepository>();
        services.AddScoped<WorkspaceRunReportPipeline>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new PrivateNotificationConfiguration("/run/secrets/notifications/registry.json"));
        services.AddSingleton(new NotificationNetworkPolicy());
        services.AddSingleton<INotificationTransport, NotificationTransport>();
        services.AddScoped<NotificationSender>();
        services.AddScoped<INotificationRequestAuthorizer, NotificationRequestAuthorizer>();
        services.AddScoped<IApplicationRepository, ApplicationRepository>();
        services.AddScoped<IContainerUpdateRepository, ContainerUpdateRepository>();
        services.AddScoped<IDockerEventRepository, DockerEventRepository>();
        services.AddScoped<IGlobalSearchRepository, GlobalSearchRepository>();
        services.AddScoped<IRoleMappingRepository, RoleMappingRepository>();
        services.AddSingleton<IAdministratorGroupConfiguration, AdministratorGroupConfiguration>();
        services.AddScoped<IMetricsQuery, MetricsQuery>();
        services.AddScoped<ResourceLeaseManager>();
        services.AddScoped<IIdentityDirectory, AuthentikIdentityDirectory>();
        services.AddScoped<IPrivilegedIdentityDirectory>(provider => provider.GetRequiredService<IIdentityDirectory>() as IPrivilegedIdentityDirectory
            ?? throw new InvalidOperationException("Authoritative privileged identity is unavailable."));
        services.AddScoped<IIdentityManager>(provider => provider.GetRequiredService<IIdentityDirectory>() as IIdentityManager
            ?? throw new InvalidOperationException("The identity directory does not support management operations."));
        services.AddScoped<XuanyuanCatalogProvider>();
        services.AddScoped<ICatalogRefresher>(provider => provider.GetRequiredService<XuanyuanCatalogProvider>());
        services.AddScoped<ICatalogVersions>(provider => new CatalogVersions(
            provider.GetRequiredService<XuanyuanCatalogProvider>(), provider.GetRequiredService<IAgentGateway>(),
            provider.GetRequiredService<IHttpClientFactory>()));
        services.AddScoped<ICatalogProvider>(provider => new BundledCatalogProvider(
            provider.GetRequiredService<XuanyuanCatalogProvider>(), provider.GetRequiredService<IAgentGateway>()));
        services.AddSingleton<AgentGateway>();
        services.AddSingleton<IWorkspaceStorageGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceLifecycleGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceArchiveGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceRestoreExecutor>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceRestoreObserver>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceRetirementGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceRunnerGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceSourceGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceSourceDownloadGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceSourceDiffGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWorkspaceTestArtifactGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IAgentGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IReleaseAuditScanGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IHostProcessGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IHostTerminalGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerTerminalGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerFileGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerFileWriteGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerFileHistoryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerDirectoryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecursivePermissionGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecursiveOwnershipGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecursiveAclGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecursiveAclRestoreGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerPermissionGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecycleGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecycleRestoreGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecyclePurgeGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecycleArchiveGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecycleArchiveRetirementGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerOwnershipGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerAclGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerAclHistoryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerRecursiveAclHistoryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerAclRestoreSourceGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerCopyGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerMoveGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IContainerUploadRecoveryGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<INotificationPrivateGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IManagementQuery>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<PortalService>();
        services.AddSingleton(new TavernAccessPolicy(configuration["Tavern:UseGroupIds"], configuration["Tavern:TransferGroupIds"]));
        services.AddSingleton<ITavernCardLinkSource>(_ => new TavernCardLinkSource(configuration["Tavern:CardEgressProxy"]));
        services.AddScoped<ITavernCharacterRepository, TavernCharacterRepository>();
        services.AddScoped<TavernCharacters>();
        services.AddScoped<ITavernConversationRepository, TavernConversationRepository>();
        services.AddScoped<TavernConversations>();
        services.AddSingleton<ITavernTextTokenizer, TavernTextTokenizer>();
        services.AddSingleton<ITavernTimeFormatterFactory, TavernTimeFormatterFactory>();
        services.AddSingleton(provider =>
        {
            var factory = provider.GetRequiredService<ITavernTimeFormatterFactory>();
            // Fixed code only: prepare before a request's bounded world scan.
            using var warmup = factory.Create(new(DateTimeOffset.UnixEpoch, "UTC"), CancellationToken.None);
            warmup.Format("x");
            return new TavernTimeOperations(provider.GetRequiredService<TimeProvider>(), factory);
        });
        services.AddScoped<TavernContext>();
        services.AddScoped<ITavernPromptRepository, TavernPromptRepository>();
        services.AddScoped<TavernPrompts>();
        services.AddScoped<ITavernTemplateRepository, TavernTemplateRepository>();
        services.AddScoped<ITavernStorySyntaxParser, TavernStorySyntaxParser>();
        services.AddScoped<TavernTemplateSettingsService>();
        services.AddSingleton<ITavernTemplateCatalog, TavernBuiltinTemplateCatalog>();
        services.AddScoped<TavernTemplateCatalogService>();
        services.AddScoped<ITavernAuthorNoteRepository, TavernAuthorNoteRepository>();
        services.AddScoped<TavernAuthorNotes>();
        services.AddScoped<ITavernPersonaRepository, TavernPersonaRepository>();
        services.AddScoped<TavernPersonas>();
        services.AddScoped<ITavernWorldBookRepository, TavernWorldBookRepository>();
        services.AddScoped<TavernWorldBooks>();
        services.AddScoped<ITavernWorldBookBindingRepository, TavernWorldBookBindingRepository>();
        services.AddScoped<TavernWorldBookBindings>();
        services.AddScoped<ITavernWorldScanSettingsRepository, TavernWorldScanSettingsRepository>();
        services.AddScoped<TavernWorldScanSettingsService>();
        services.AddScoped<ITavernWorldTimedRepository, TavernWorldTimedRepository>();
        services.AddScoped<TavernWorldTimedActivation>();
        services.AddSingleton<ITavernRegexRuntimeFactory, TavernRegexRuntimeFactory>();
        services.AddScoped<ITavernRegexSettingsRepository, TavernRegexSettingsRepository>();
        services.AddScoped<TavernRegexSettingsService>();
        services.AddSingleton<ITavernWorldKeywordRuntimeFactory, TavernWorldKeywordRuntimeFactory>();
        services.AddScoped<TavernWorldKeywordScan>();
        services.AddScoped<ITavernCharacterWorldBookRepository, TavernCharacterWorldBookRepository>();
        services.AddScoped<TavernCharacterWorldBooks>();
        services.AddSingleton<TavernCardImportPreviews>();
        services.AddScoped<OverviewService>();
        services.AddScoped<OperationService>();
        services.AddScoped<JobRetryService>();
        services.AddScoped<HostProcessService>();
        services.AddScoped<GovernanceService>();
        services.AddScoped<ApplicationService>();
        services.AddScoped<ApplicationConfigurationService>();
        services.AddScoped<ContainerUpdateService>();
        services.AddScoped<ContainerDiagnosticService>();
        services.AddScoped<DockerEventService>();
        services.AddScoped<GlobalSearchService>();
        services.AddScoped<RoleMappingService>();

        return services;
    }
}
