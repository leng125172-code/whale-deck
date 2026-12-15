using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

[SupportedOSPlatform("linux")]
public sealed partial class RegisteredWebsitePublicationGateway
{
    internal async Task<WebsiteHomepageObservation> CheckHomepageAsync(StaticSiteRuntimePlan plan,
        WebsiteDraftSnapshot site, int listenerIndex, int hostnameIndex, Action recheck, CancellationToken token)
    {
        var route = site.Routing;
        if (plan.TopologySha256 != Binding.TopologySha256 || listenerIndex >= route.Listeners.Count ||
            hostnameIndex >= Math.Max(route.Hostnames.Count, 1)) throw WebsitePublicationData.Invalid();
        var listener = route.Listeners[listenerIndex];
        if (!Binding.Allocation.Contains(listener)) throw WebsitePublicationData.Invalid();
        var binding = plan.Bindings.Single(item => item.Host == listener);
        var name = route.Hostnames.Count == 0
            ? SiteHomepageCheck.DefaultHost(plan.HostConfiguration)
            : route.Hostnames[hostnameIndex];
        var tls = site.Tls is { } selected && selected.Listeners.Contains(listener)
            ? new SiteRuntimeTlsProbe(selected.CertificateId, selected.CertificateVersion, selected.PublicSha256) : null;
        var probe = new SiteRuntimeProbe(binding.ContainerPort, name, tls);
        if (!SiteTlsHealthProbe.ValidProbe(probe)) throw WebsitePublicationData.Invalid();
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true);
            StaticSitePublication.RequireCertificateStageState(_files, plan.Generation, Binding.TopologySha256);
            if (_files.Read("generations/" + plan.Generation + "/sites.conf", 4 * 1024 * 1024) != plan.Include)
                throw new InvalidOperationException("SITE_PUBLICATION_ARTIFACT_CHANGED");
            recheck();
            return await SiteHomepageCheck.MeasureAsync(listener, probe, plan.Generation, _files, token);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }
}

[SupportedOSPlatform("linux")]
internal static class SiteHomepageCheck
{
    internal static string DefaultHost(StaticSiteConfiguration configuration)
    {
        // A named site might own the conventional placeholder on the same socket.
        var names = configuration.Sites.SelectMany(s => s.Hostnames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i <= names.Count; i++)
        {
            var name = FormattableString.Invariant($"whaledeck-default-{i}.invalid");
            if (!names.Contains(name)) return name;
        }
        throw WebsitePublicationData.Invalid();
    }

    internal static async Task<WebsiteHomepageObservation> MeasureAsync(SiteListener listener, SiteRuntimeProbe probe,
        string generation, SitePublicationFiles files, CancellationToken token)
    {
        var local = NetworkInterface.GetAllNetworkInterfaces().SelectMany(item => item.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address).Distinct().ToArray();
        var address = SiteHostHttpProbe.ProbeAddress(listener, local);
        var start = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        WebsiteHomepageObservation Result(string code, int? status = null) =>
            new(code, status, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds, probe.Tls is not null);
        try
        {
            int status;
            if (probe.Tls is { } tls)
            {
                var dir = WebsiteDraftTls.RevisionDirectory(tls.CertificateId, tls.CertificateVersion, tls.PublicSha256)["/runtime/".Length..];
                var chain = files.Read(dir + "/fullchain.pem", WebsiteCertificateMaterial.MaximumChainPemCharacters);
                using var expected = WebsitePublishedPeer.ReadLeaf(chain, tls.PublicSha256);
                using var socket = new TcpClient(address.AddressFamily);
                await socket.ConnectAsync(address, listener.Port, deadline.Token);
                status = await SiteTlsHealthProbe.VerifyAsync(socket.GetStream(), expected, probe.Host, generation,
                    TimeProvider.System, deadline.Token);
            }
            else
            {
                using var handler = new SocketsHttpHandler
                {
                    UseProxy = false, UseCookies = false, AllowAutoRedirect = false, MaxResponseHeadersLength = 16
                };
                using var client = new HttpClient(handler);
                using var request = new HttpRequestMessage(HttpMethod.Head, new UriBuilder("http", address.ToString(), listener.Port).Uri);
                request.Headers.Host = probe.Host;
                using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (!reply.Headers.TryGetValues("X-WhaleDeck-Site-Generation", out var values) ||
                    !values.SequenceEqual(new[] { generation })) return Result("GenerationMismatch");
                status = (int)reply.StatusCode;
            }
            return status is >= 200 and <= 599 ? Result("Response", status) : Result("ConnectionFailed");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Result("Timeout"); }
        catch (InvalidOperationException e) when (e.Message == "SITE_RUNTIME_TLS_GENERATION_UNCONFIRMED")
        { return Result("GenerationMismatch"); }
        catch (Exception e) when (probe.Tls is not null && (e is CryptographicException or WebsiteCertificateException ||
            e is InvalidOperationException { Message: "SITE_RUNTIME_TLS_PEER_UNCONFIRMED" }))
        { return Result("TlsFailed"); }
        catch (Exception e) when (e is HttpRequestException or SocketException) { return Result("ConnectionFailed"); }
    }
}
