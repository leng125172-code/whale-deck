using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.Infrastructure;

public static class WebsitePublicationRegistration
{
    public static IServiceCollection AddWebsiteManagement(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddWebsitePublicationExecution(configuration);
        services.AddSingleton<IWebsitePublicationPlanProtector, WebsitePublicationPlanProtector>();
        services.AddScoped<IWebsitePublicationStatusRepository, WebsitePublicationRepository>();
        services.AddScoped<WebsiteManagement>();
        services.AddScoped<WebsiteHomepage>();
        services.AddScoped<WebsiteAvailability>();
        services.AddScoped<IWebsiteAvailabilityStore, WebsiteAvailabilityStore>();
        services.AddScoped<IWebsiteHomepageSource, WebsitePublicationRepository>();
        services.AddScoped<WebsiteTraffic>();
        services.AddScoped<IWebsiteTrafficReader, WebsiteTrafficReader>();
        // A scoped alias would dispose the shared Agent channel when the first request ends.
        services.AddSingleton<IWebsiteHomepageGateway>(sp => sp.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWebsiteTrafficGateway>(sp => sp.GetRequiredService<AgentGateway>());
        services.AddScoped<WebsiteCertificateManagement>();
        services.AddScoped<IWebsiteCertificateRepository, WebsiteCertificateRepository>();
        services.AddScoped<IWebsiteCertificatePublicReader, WebsiteCertificatePublicReader>();
        services.AddScoped<WebsiteCertificateInspection>();
        services.AddScoped<WebsiteCertificateExpiry>();
        services.AddSingleton<IWebsiteAcmeClient, Sites.WebsiteAcmeClient>();
        services.AddScoped<WebsiteAcmeOrders>();
        services.AddScoped<IWebsiteAcmeOrders>(sp => sp.GetRequiredService<WebsiteAcmeOrders>());
        services.AddScoped<IWebsiteAcmeRenewalStore>(sp => sp.GetRequiredService<WebsiteAcmeOrders>());
        services.AddScoped<WebsiteAcmeRenewals>();
        services.AddScoped<WebsiteAcmeManagement>();
        services.AddScoped<WebsiteAcmeIssuance>();
        services.AddSingleton<IWebsiteHttp01Gateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddScoped<IWebsiteCertificateRevocationStore, WebsiteCertificateRevocationStore>();
        services.AddSingleton<WebsiteCertificateChainCheck>();
        services.AddSingleton<IWebsiteCertificateCrlSource, Sites.WebsiteCertificateCrlSource>();
        services.AddSingleton<WebsiteCertificateCrlCheck>();
        services.AddSingleton<WebsiteCrlPathCheck>();
        services.AddSingleton<WebsiteCertificateKeyProtector>();
        services.AddSingleton<IWebsiteCertificateKeyProtector>(provider => provider.GetRequiredService<WebsiteCertificateKeyProtector>());
        services.AddSingleton<IWebsiteCertificateRuntimeSealer, WebsiteCertificateRuntimeSealer>();
        return services;
    }

    public static IServiceCollection AddWebsitePublicationExecution(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IWebsiteExpiryReader, WebsiteExpiryReader>();
        services.AddScoped<IWebsitePublicationDeliveryRetention, WebsitePublicationDeliveryRetentionRepository>();
        services.AddScoped<IWebsitePublicationCertificateSource, WebsitePublicationRepository>();
        services.AddScoped<WebsitePublicationCertificateStaging>();
        services.AddSingleton<IWebsitePublicationCertificateGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton(new WebsitePublicationWorkerPolicy(configuration.GetValue<bool>("Websites:Enabled")));
        services.AddScoped<IWebsitePublicationRepository, WebsitePublicationRepository>();
        services.AddScoped<IWebsitePublicationPlanningRepository, WebsitePublicationRepository>();
        services.AddScoped<IWebsiteDraftRepository, WebsiteDraftRepository>();
        services.AddScoped<IWebsitePublicationWorkSource, WebsitePublicationWorkSource>();
        services.AddScoped<WebsiteAuthorization>(); services.AddScoped<WebsitePublicationJobDispatcher>();
        services.AddSingleton<IWebsitePublicationGateway>(provider => provider.GetRequiredService<AgentGateway>());
        services.AddSingleton<IWebsitePublicationPolicySource>(provider => provider.GetRequiredService<AgentGateway>());
        return services;
    }
}
