using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Context;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Json;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class ForwarderFailureDiagnosticsTests
{
    private const string Secret = "synthetic-sensitive-query-cookie-and-scope";

    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    public async Task SuccessfulForwardingAndPermissionRefusalDoNotCreateFailureEvents(int status)
    {
        await using var fixture = await Fixture.Start(status);
        using var response = await fixture.Client.GetAsync("/api/v1/applications");
        await fixture.Sink.RequestFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Empty(fixture.Failures);
        Assert.Equal(1, fixture.Requests);
    }

    [Fact]
    public async Task RealFiveSecondDeadlineReportsItsActualForwarderErrorWithoutRetry()
    {
        await using var fixture = await Fixture.Start(200, stall: true);
        var started = Stopwatch.StartNew();
        using var response = await fixture.Client.GetAsync("/api/v1/jobs/00000000-0000-0000-0000-000000000001?code=" + Secret);
        await fixture.Sink.RequestFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Whale Deck 维护中", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, fixture.Requests);
        var failure = Assert.Single(fixture.Failures);
        Assert.Equal("RequestTimedOut", Scalar(failure, "FailureKind"));
        Assert.Equal("Jobs", Scalar(failure, "RequestFamily"));
        Assert.Equal("Gateway", Scalar(failure, "ProxyKind"));
        Assert.Equal(503, Scalar(failure, "StatusCode"));
        Assert.InRange((long)Scalar(failure, "ElapsedMilliseconds")!, 4500, 15000);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(15));
        AssertSanitized(failure);
        Assert.Equal(ForwarderError.RequestTimedOut.ToString(), Scalar(failure, "FailureKind"));
    }

    [Theory]
    [InlineData(WebsiteApiProxyConfiguration.ClusterId, "Website", "/api/v1/websites/" + Secret + "/draft", "Websites")]
    [InlineData(WebsiteApiProxyConfiguration.ClusterId, "Website", "/api/v1/websites/certificates/" + Secret + "/inspection", "WebsiteCertificates")]
    [InlineData(WebsiteApiProxyConfiguration.AcmeLookup, "Website", "/api/v1/websites/certificates/acme/" + Secret + "/review", "WebsiteAcme")]
    [InlineData("gateway", "Gateway", "/api/v1/applications", "Applications")]
    [InlineData(CatalogProxyConfiguration.ClusterId, "Catalog", CatalogProxyConfiguration.WorkspacePath, "WorkspaceCatalog")]
    [InlineData(CatalogProxyConfiguration.ClusterId, "Catalog", CatalogProxyConfiguration.ImagePath, "ImageUpdate")]
    [InlineData("authentik", "Identity", "/api/v3/flows/executor/private-id/", "IdentityFlow")]
    [InlineData("private-cluster-" + Secret, "Dedicated", "/private/" + Secret, "Other")]
    public async Task UpstreamServerErrorIsObservableWithoutLeakingAmbientScopesOrChangingItsBody(
        string cluster, string expectedProxy, string path, string expectedFamily)
    {
        await using var fixture = await Fixture.Start(503, cluster: cluster);
        using var response = await fixture.Client.GetAsync(path + "?token=" + Secret);
        await fixture.Sink.RequestFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(Secret, await response.Content.ReadAsStringAsync());
        var failure = Assert.Single(fixture.Failures);
        Assert.Equal("UpstreamServerError", Scalar(failure, "FailureKind"));
        Assert.Equal(expectedProxy, Scalar(failure, "ProxyKind"));
        Assert.Equal(expectedFamily, Scalar(failure, "RequestFamily"));
        AssertSanitized(failure);
        Assert.Equal(1, fixture.Requests);
        // Suspending the failure event's ambient context must not clear its caller's scope.
        Assert.Contains(fixture.Sink.Events, item => item.MessageTemplate.Text == "Scope restoration check" &&
            item.Properties.TryGetValue("PrivateDiagnosticFixture", out var value) && ((ScalarValue)value).Value as string == Secret);
    }

    [Fact]
    public async Task HtmlGatewayErrorReportsTheFinalMaintenanceStatusWithoutASecondRequest()
    {
        await using var fixture = await Fixture.Start(502, mediaType: "text/html", transformHtml: true);
        using var response = await fixture.Client.GetAsync("/api/v1/jobs/00000000-0000-0000-0000-000000000001");
        await fixture.Sink.RequestFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Whale Deck 维护中", body);
        Assert.DoesNotContain(Secret, body);
        var failure = Assert.Single(fixture.Failures);
        Assert.Equal("UpstreamServerError", Scalar(failure, "FailureKind"));
        Assert.Equal(503, Scalar(failure, "StatusCode"));
        Assert.Equal(1, fixture.Requests);
        AssertSanitized(failure);
    }

    [Fact]
    public async Task RefusedRealConnectionReportsCategoryWithoutTheDestinationOrExceptionMessage()
    {
        await using var fixture = await Fixture.Start(200, refuseConnection: true);
        using var response = await fixture.Client.GetAsync("/api/v1/applications?password=" + Secret);
        await fixture.Sink.RequestFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var failure = Assert.Single(fixture.Failures);
        Assert.Equal("Request", Scalar(failure, "FailureKind"));
        Assert.Equal("Http", Scalar(failure, "ExceptionKind"));
        Assert.Equal(0, fixture.Requests);
        AssertSanitized(failure);
    }

    private static object? Scalar(LogEvent value, string key) => ((ScalarValue)value.Properties[key]).Value;

    private static void AssertSanitized(LogEvent value)
    {
        Assert.Equal(LogEventLevel.Warning, value.Level);
        Assert.Null(value.Exception);
        using var output = new StringWriter();
        new JsonFormatter().Format(value, output);
        var serialized = output.ToString();
        Assert.DoesNotContain(Secret, serialized);
        Assert.DoesNotContain("http://", serialized);
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000001", serialized);
        Assert.DoesNotContain("Connection refused", serialized);
        Assert.DoesNotContain("RequestPath", value.Properties.Keys);
        Assert.DoesNotContain("PrivateDiagnosticFixture", value.Properties.Keys);
        Assert.DoesNotContain("QueryString", value.Properties.Keys);
    }

    private sealed class Capture : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public TaskCompletionSource RequestFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Emit(LogEvent logEvent)
        {
            Events.Enqueue(logEvent);
            if (logEvent.MessageTemplate.Text == "Scope restoration check") RequestFinished.TrySetResult();
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private static readonly Action<Microsoft.Extensions.Logging.ILogger, Exception?> CheckScope =
            LoggerMessage.Define(LogLevel.Warning, new EventId(1), "Scope restoration check");
        private readonly string directory = Path.Combine(Path.GetTempPath(), "wd-forwarder-diagnostic-" + Guid.NewGuid().ToString("N"));
        private WebApplication? upstream, proxy;
        public Capture Sink { get; } = new();
        public HttpClient Client { get; private set; } = null!;
        public int Requests;
        public IEnumerable<LogEvent> Failures => Sink.Events.Where(item =>
            item.Properties.TryGetValue("SourceContext", out var source) &&
            ((ScalarValue)source).Value as string == typeof(ForwarderFailureDiagnostics).FullName);

        public static async Task<Fixture> Start(int status, bool stall = false, bool refuseConnection = false, string cluster = "gateway",
            string mediaType = "application/problem+json", bool transformHtml = false)
        {
            var fixture = new Fixture();
            try
            {
                Directory.CreateDirectory(fixture.directory);
                var path = Path.Combine(fixture.directory, "status.json");
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { state = "updating", message = "fixed diagnostic fixture" }));
                fixture.upstream = Builder().Build();
                fixture.upstream.Run(async context =>
                {
                    Interlocked.Increment(ref fixture.Requests);
                    if (stall) await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                    context.Response.StatusCode = status;
                    context.Response.ContentType = mediaType;
                    await context.Response.WriteAsync(Secret);
                });
                await fixture.upstream.StartAsync();
                var address = Assert.Single(fixture.upstream.Urls);
                if (refuseConnection) await fixture.upstream.StopAsync();
                var builder = Builder();
                builder.Host.UseSerilog(new LoggerConfiguration().Enrich.FromLogContext().WriteTo.Sink(fixture.Sink).CreateLogger(), dispose: true);
                builder.Services.AddSingleton(_ => new MaintenanceStatusReader(new HttpClient(new NoProbe()), TimeProvider.System));
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Maintenance:StatusPath"] = path }).Build();
                builder.Services.AddReverseProxy().LoadFromMemory(
                    [new RouteConfig { RouteId = "diagnostic-fixture", ClusterId = cluster, Match = new() { Path = "{**path}" } }],
                    [new ClusterConfig { ClusterId = cluster, HttpRequest = new() { ActivityTimeout = TimeSpan.FromSeconds(5) },
                        Destinations = new Dictionary<string, DestinationConfig> { ["fixed"] = new() { Address = address } } }])
                    .AddTransforms(context => { if (transformHtml) MaintenanceUnavailableResponse.Configure(context, configuration); });
                fixture.proxy = builder.Build();
                fixture.proxy.Use(async (context, next) =>
                {
                    using var scope = LogContext.PushProperty("PrivateDiagnosticFixture", Secret);
                    using var requestPath = LogContext.PushProperty("RequestPath", context.Request.Path.Value);
                    using var query = LogContext.PushProperty("QueryString", context.Request.QueryString.Value);
                    await next();
                    CheckScope(fixture.proxy.Logger, null);
                });
                fixture.proxy.UseMiddleware<ForwarderFailureDiagnostics>();
                fixture.proxy.UseStatusCodePages(async context =>
                {
                    if (context.HttpContext.Response.StatusCode is 502 or 503 or 504)
                        await MaintenanceUnavailableResponse.WritePageAsync(context.HttpContext, path);
                });
                fixture.proxy.MapReverseProxy();
                await fixture.proxy.StartAsync();
                fixture.Client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                { BaseAddress = new(Assert.Single(fixture.proxy.Urls)) };
                fixture.Client.DefaultRequestHeaders.Add("Cookie", "fixture=" + Secret);
                fixture.Client.DefaultRequestHeaders.Add("Authorization", "Bearer " + Secret);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (proxy is not null) await proxy.DisposeAsync();
            if (upstream is not null) await upstream.DisposeAsync();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private sealed class NoProbe : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A fixed update-state fixture must not probe or retry an upstream.");
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }
}
