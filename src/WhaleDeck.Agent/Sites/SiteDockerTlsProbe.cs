using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Agent.Sites;

internal static class SiteDockerTlsProbe
{
    internal static async Task VerifyAsync(string containerId, SiteRuntimeProbe probe, X509Certificate2 expected,
        string generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("/usr/bin/docker") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[] { "exec", "-i", containerId, "/bin/busybox", "nc", "-w", "2", "127.0.0.1", probe.Port.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("SITE_RUNTIME_TLS_TRANSPORT_FAILED");
        using var cancel = token.Register(() => Kill(process));
        var errors = DrainErrors(process);
        try
        {
            using var stream = new SiteTlsDuplexStream(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
            await SiteTlsHealthProbe.VerifyAsync(stream, expected, probe.Host, generation, TimeProvider.System, token);
        }
        finally
        {
            process.StandardInput.Close();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await process.WaitForExitAsync(cleanup.Token); }
            catch (OperationCanceledException)
            {
                Kill(process);
                using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(reap.Token);
            }
            try { await errors.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None); }
            catch (Exception error) when (error is IOException or TimeoutException) { }
        }
    }

    private static async Task DrainErrors(Process process)
    {
        var bytes = new byte[1024]; var total = 0;
        while (true)
        {
            var count = await process.StandardError.BaseStream.ReadAsync(bytes);
            if (count == 0) return;
            total += count;
            if (total > 4096) { Kill(process); throw new IOException("SITE_RUNTIME_TLS_TRANSPORT_BUDGET"); }
        }
    }
    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
