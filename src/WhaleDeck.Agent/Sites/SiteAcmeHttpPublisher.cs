using System.Runtime.Versioning;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>One temporary responder per registered runtime. Never serves the Agent API or a TCP port.</summary>
[SupportedOSPlatform("linux")]
public sealed class SiteAcmeHttpPublisher(string registeredRoot, StaticSiteRuntimePlan plan, Guid siteId,
    Func<CancellationToken, Task> authorize) : IWebsiteAcmeChallenges
{
    public async Task<IAsyncDisposable> PublishAsync(WebsiteAcmeChallenge challenge, CancellationToken token)
    {
        WebsiteHttp01.RequireRoute(plan, siteId, challenge);
        await authorize(token);
        var files = new SitePublicationFiles(registeredRoot, existingOnly: true);
        var exclusive = files.ClaimHttp01(out var path);
        WebApplication? app = null;
        CancellationTokenSource? deadline = null;
        try
        {
            deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
            builder.WebHost.UseKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.MaxRequestBodySize = 0;
                options.Limits.MaxRequestHeadersTotalSize = 4096;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(3);
                options.ListenUnixSocket(path, listen => listen.Protocols = HttpProtocols.Http1);
            });
            builder.Logging.ClearProviders();
            app = builder.Build();
            var target = "/.well-known/acme-challenge/" + challenge.Token;
            var payload = Encoding.ASCII.GetBytes(challenge.KeyAuthorization);
            var ready = false;
            app.Run(async context =>
            {
                var request = context.Request;
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                context.Response.Headers.CacheControl = "no-store";
                if (!Volatile.Read(ref ready) || deadline.IsCancellationRequested ||
                    !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) ||
                    !string.Equals(request.Host.Value, challenge.Hostname, StringComparison.OrdinalIgnoreCase) ||
                    request.Headers["X-Website-Id"].ToString() != siteId.ToString("N") ||
                    request.Headers["X-Website-Generation"].ToString() != plan.Generation ||
                    context.Features.Get<IHttpRequestFeature>()?.RawTarget != target) return;
                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "application/octet-stream";
                context.Response.ContentLength = payload.Length;
                if (HttpMethods.IsGet(request.Method)) await context.Response.Body.WriteAsync(payload, context.RequestAborted);
            });
            await app.StartAsync(deadline.Token);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await authorize(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            Volatile.Write(ref ready, true);
            return new Lease(app, deadline, exclusive);
        }
        catch
        {
            try { if (app is not null) await app.DisposeAsync(); }
            finally { deadline?.Dispose(); await exclusive.DisposeAsync(); }
            throw;
        }
    }

    private sealed class Lease(WebApplication app, CancellationTokenSource deadline, FileStream exclusive) : IAsyncDisposable
    {
        private int disposed;
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            await deadline.CancelAsync();
            try { await app.DisposeAsync(); }
            finally { deadline.Dispose(); await exclusive.DisposeAsync(); }
        }
    }
}

internal sealed partial class SitePublicationFiles
{
    internal FileStream ClaimHttp01(out string path)
    {
        path = Resolve("http01.sock");
        if (Encoding.UTF8.GetByteCount(path) > 107) throw new InvalidOperationException("WEBSITE_ACME_SOCKET_PATH_TOO_LONG");
        var gate = Resolve("http01.lock");
        var file = new FileStream(gate, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = PrivateFile
        });
        try
        {
            CheckFile(gate, 0);
            // Only an orphaned socket from our runtime may remain after the previous process exited.
            if (File.Exists(path))
            {
                var entry = Stat(path);
                if ((entry.Mode & 61440) != 49152 || entry.Uid != GetUid() || entry.Links != 1) throw Invalid();
                File.Delete(path);
            }
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
