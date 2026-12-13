using System.Runtime.Versioning;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.Agent.Sites;

/// <summary>One approved installation operation; does not block the Agent's other management services.</summary>
[SupportedOSPlatform("linux")]
public sealed partial class WebsiteRuntimeService(WebsiteRuntimeRegistration registration, BoundedProcessRunner runner,
    ILogger<WebsiteRuntimeService> logger) : BackgroundService, IWebsitePublicationHostResolver
{
    private WebsitePublicationRpcHost? _host;
    public WebsitePublicationRpcHost? CurrentHost => Volatile.Read(ref _host);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var stage = "registered-policy";
        try
        {
            await registration.RequireCurrent(stoppingToken);
            stage = "private-state";
            var manager = new SiteRuntimeProvisioning(runner, registration.Registry, registration.ResourceId,
                registration.ImageId, registration.RuntimeUser, registration.Content);
            stage = "runtime-creation";
            var receipt = await manager.CreateAsync(registration.OperationId, registration.Allocation, registration.ProtectedListeners,
                registration.RequireCurrent, stoppingToken);
            if (receipt.Outcome != "Ready") throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            stage = "private-rpc";
            var host = await WebsitePublicationRpcHost.OpenAsync(manager, registration.Allocation, registration.ProtectedListeners,
                registration.RequireCurrent, stoppingToken);
            await registration.RequireCurrent(stoppingToken);
            Volatile.Write(ref _host, host);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            // Unknown creation remains fenced by the original durable operation. Do not retry it on a timer.
            Deferred(logger, stage);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Website runtime remains unavailable with code WEBSITE_RUNTIME_REGISTRATION_DEFERRED at stage {Stage}")]
    private static partial void Deferred(ILogger logger, string stage);
}
