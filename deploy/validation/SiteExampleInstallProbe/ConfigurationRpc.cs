using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

internal static class ConfigurationRpc
{
    internal static async Task<WebApplication> StartAsync(IConfiguration configuration, ResourceRegistry registry,
        DockerEngine docker, BoundedProcessRunner runner, ApplicationConfigurationManager manager,
        ManagedActionExecutor executor, CancellationToken token)
    {
        var socket = configuration["Agent:SocketPath"] ?? throw new InvalidOperationException();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddConfiguration(configuration);
        builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc(options =>
        {
            options.Interceptors.Add<CapabilityInterceptor>();
            options.Interceptors.Add<AgentErrorInterceptor>();
        });
        builder.Services.AddSingleton<PeerCredentialPolicy>();
        builder.Services.AddSingleton<CapabilityValidator>();
        builder.Services.AddSingleton<OperationStore>();
        builder.Services.AddSingleton<PlanStore>();
        builder.Services.AddSingleton<ManagedResourcePlanner>();
        builder.Services.AddSingleton<OperationCoordinator>();
        builder.Services.AddSingleton<ComposeProjectManager>();
        builder.Services.AddSingleton<ApplicationBackupManager>();
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton(docker);
        builder.Services.AddSingleton(runner);
        builder.Services.AddSingleton(manager);
        builder.Services.AddSingleton(executor);
        var app = builder.Build();
        app.UseMiddleware<PeerCredentialGuard>();
        app.MapGrpcService<ManagedResourceGrpcService>();
        app.MapGrpcService<OperationGrpcService>();
        try
        {
            await app.StartAsync(token);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    internal static async Task VerifyAsync(AgentGateway gateway, ApplicationConfigurationResponse expected,
        CancellationToken token)
    {
        var actual = await gateway.GetApplicationConfigurationAsync(expected.ResourceId, token);
        var site = actual.SiteExample;
        var target = expected.SiteExample;
        if (actual.ResourceId != expected.ResourceId || actual.Fingerprint != expected.Fingerprint ||
            actual.Services.Single().MemoryMb != expected.Services.Single().MemoryMb ||
            site?.Running is not { } live || site.State != target.State || site.Version != target.Version ||
            site.Name != target.Name || site.HostPort != target.HostPort ||
            live.Cpus != target.Running.Cpus || live.HostPort != target.Running.HostPort ||
            live.MemoryMb != target.Running.MemoryMb || live.MatchesSaved != target.Running.MatchesSaved)
            throw new InvalidOperationException("The private RPC configuration view differs from the Agent.");
    }
}
