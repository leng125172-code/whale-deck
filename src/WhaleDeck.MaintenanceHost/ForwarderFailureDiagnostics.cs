using System.Diagnostics;
using System.Net.Sockets;
using Serilog.Context;
using Serilog.Events;
using Serilog.Parsing;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace WhaleDeck.MaintenanceHost;

/// <summary>Reports forwarding failures without recording request or exception contents.</summary>
public sealed class ForwarderFailureDiagnostics(RequestDelegate next, Serilog.ILogger logger)
{
    private static readonly MessageTemplate FailureTemplate = new MessageTemplateParser().Parse(
        "Maintenance forwarding failed: {FailureKind} {ProxyKind} {RequestFamily} {RequestMethod} {StatusCode} {ElapsedMilliseconds} {ExceptionKind} {RequestTraceId}");
    private readonly Serilog.ILogger diagnosticLogger = logger.ForContext<ForwarderFailureDiagnostics>();
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        try { await next(context); }
        finally
        {
            var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>();
            var failure = context.Features.Get<IForwarderErrorFeature>();
            if (route is not null && (failure?.Error is not (null or ForwarderError.None) || context.Response.StatusCode >= 500))
            {
                var kind = failure?.Error is { } error && error != ForwarderError.None
                    ? Enum.IsDefined(error) ? error.ToString() : "UnknownForwarderError"
                    : "UpstreamServerError";
                var cluster = route.Config.ClusterId switch
                {
                    "gateway" => "Gateway",
                    JobReadProxyConfiguration.ClusterId => "JobRead",
                    CatalogProxyConfiguration.ClusterId => "Catalog",
                    "authentik" => "Identity",
                    OidcCallbackProxyConfiguration.ClusterId or OidcPrepareProxyConfiguration.ClusterId
                        or OidcAuthorizationProxyConfiguration.ClusterId => "Oidc",
                    WebsiteApiProxyConfiguration.ClusterId or WebsiteApiProxyConfiguration.AcmeLookup
                        or WebsiteApiProxyConfiguration.AcmeOrder => "Website",
                    LivenessProxyConfiguration.ClusterId => "Liveness",
                    _ => "Dedicated"
                };
                var family = context.Request.Path.StartsWithSegments("/api/v1/jobs") ? "Jobs"
                    : context.Request.Path.StartsWithSegments(CatalogProxyConfiguration.WorkspacePath) ? "WorkspaceCatalog"
                    : context.Request.Path.StartsWithSegments(CatalogProxyConfiguration.ImagePath) ? "ImageUpdate"
                    : context.Request.Path.StartsWithSegments("/api/v1/applications") ? "Applications"
                    : context.Request.Path.StartsWithSegments("/api/v1/websites/certificates/acme") ? "WebsiteAcme"
                    : context.Request.Path.StartsWithSegments("/api/v1/websites/certificates") ? "WebsiteCertificates"
                    : context.Request.Path.StartsWithSegments("/api/v1/websites") ? "Websites"
                    : context.Request.Path.StartsWithSegments("/api/v3/flows") ? "IdentityFlow"
                    : "Other";
                var method = context.Request.Method is "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS"
                    ? context.Request.Method : "Other";
                var exceptionKind = failure?.Exception switch
                {
                    OperationCanceledException => "Cancellation",
                    TimeoutException => "Timeout",
                    SocketException => "Socket",
                    HttpRequestException => "Http",
                    IOException => "Io",
                    null => "None",
                    _ => "Other"
                };
                // ASP.NET request scopes can include a caller-controlled path. Do not let
                // those ambient properties, or exception messages, enter this event.
                using var suspended = LogContext.Suspend();
                // Write directly through the configured Serilog root. ILogger's provider
                // also enriches events from ASP.NET scopes, independently of LogContext.
                diagnosticLogger.Write(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, FailureTemplate,
                    [new("FailureKind", new ScalarValue(kind)), new("ProxyKind", new ScalarValue(cluster)),
                    new("RequestFamily", new ScalarValue(family)), new("RequestMethod", new ScalarValue(method)),
                    new("StatusCode", new ScalarValue(context.Response.StatusCode)),
                    new("ElapsedMilliseconds", new ScalarValue((long)Stopwatch.GetElapsedTime(started).TotalMilliseconds)),
                    new("ExceptionKind", new ScalarValue(exceptionKind)),
                    new("RequestTraceId", new ScalarValue(Activity.Current?.TraceId.ToHexString() ?? "None")),
                    new("EventId", new StructureValue([new("Id", new ScalarValue(1701)),
                        new("Name", new ScalarValue("MaintenanceForwarderFailure"))]))]));
            }
        }
    }

}
