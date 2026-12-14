using System.Runtime.Versioning;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

[SupportedOSPlatform("linux")]
public sealed partial class DockerStaticSiteRuntime
{
    public async Task ValidateTlsPlanAsync(StaticSiteRuntimePlan plan, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.TopologySha256 != TopologySha256) throw new InvalidOperationException("SITE_PUBLICATION_TOPOLOGY_CHANGED");
        await CheckIdentityAsync(token);
        var files = new SitePublicationFiles(_root, existingOnly: true);
        foreach (var reference in plan.TlsReferences ?? [])
        {
            token.ThrowIfCancellationRequested();
            var site = plan.HostConfiguration.Sites.Single(site => site.Id == reference.SiteId);
            var selected = reference.Selection;
            foreach (var hostname in site.Hostnames)
            {
                using var certificate = files.ReadTlsPeer(new(selected.CertificateId, selected.CertificateVersion, selected.PublicSha256), hostname, TimeProvider.System);
            }
        }
        await CheckIdentityAsync(token);
    }

    private async Task VerifyTlsProbeAsync(string generation, SiteRuntimeProbe probe, CancellationToken token)
    {
        using var expected = new SitePublicationFiles(_root, existingOnly: true).ReadTlsPeer(probe.Tls!, probe.Host, TimeProvider.System);
        for (var attempt = 0; attempt < 30; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { await SiteDockerTlsProbe.VerifyAsync(InstanceId, probe, expected, generation, token); return; }
            catch (InvalidOperationException)
            {
                if (attempt == 29) throw;
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
            }
        }
        throw new InvalidOperationException("SITE_RUNTIME_TLS_PEER_UNCONFIRMED");
    }
}
