using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

internal static class SiteHostPortGuard
{
    internal static void RequireLocalBindings(StaticSiteRuntimePlan plan, IReadOnlyCollection<IPAddress> localAddresses)
    {
        if (plan.Bindings.Count is < 1 or > 128 || localAddresses.Count > 1024) throw Invalid();
        foreach (var binding in plan.Bindings)
        {
            var address = IPAddress.Parse(binding.Host.Address);
            if (!address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
                !IPAddress.IsLoopback(address) && !localAddresses.Contains(address)) throw Invalid();
        }
    }

    internal static void RequireNoOverlap(StaticSiteRuntimePlan plan, IReadOnlyList<SiteListener> protectedListeners)
    {
        // A protected IPv6 wildcard may also hold IPv4 through a dual-stack socket. Its
        // effective mode is not assumed from the IP string: conservatively reserve both.
        var expanded = protectedListeners.SelectMany(listener => IPAddress.Parse(listener.Address).Equals(IPAddress.IPv6Any)
            ? new[] { listener, new SiteListener("0.0.0.0", listener.Port) } : new[] { listener }).ToArray();
        foreach (var binding in plan.Bindings)
        foreach (var other in expanded)
        {
            var address = IPAddress.Parse(other.Address);
            var wanted = IPAddress.Parse(binding.Host.Address);
            if (binding.Host.Port == other.Port && address.AddressFamily == wanted.AddressFamily &&
                (address.Equals(wanted) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                 wanted.Equals(IPAddress.Any) || wanted.Equals(IPAddress.IPv6Any))) throw Invalid();
        }
    }

    [SupportedOSPlatform("linux")]
    internal static Task CheckAsync(BoundedProcessRunner runner, StaticSiteRuntimePlan plan,
        IReadOnlyList<SiteListener> protectedListeners, CancellationToken token) => CheckCoreAsync(runner, plan, protectedListeners, null, token);

    [SupportedOSPlatform("linux")]
    internal static async Task CheckStoppedResumeAsync(BoundedProcessRunner runner, StaticSiteRuntimePlan plan,
        IReadOnlyList<SiteListener> protectedListeners, DockerStaticSiteRuntime runtime, CancellationToken token)
    {
        await runtime.CheckStoppedIdentityAsync(token);
        await CheckCoreAsync(runner, plan, protectedListeners, runtime.InstanceId, token);
        await runtime.CheckStoppedIdentityAsync(token);
    }

    [SupportedOSPlatform("linux")]
    private static async Task CheckCoreAsync(BoundedProcessRunner runner, StaticSiteRuntimePlan plan,
        IReadOnlyList<SiteListener> protectedListeners, string? verifiedStoppedId, CancellationToken token)
    {
        var local = NetworkInterface.GetAllNetworkInterfaces().SelectMany(item => item.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address).Distinct().ToArray();
        RequireLocalBindings(plan, local);
        RequireNoOverlap(plan, protectedListeners);
        var listed = await runner.RunAsync("/usr/bin/docker", ["ps", "-a", "--no-trunc", "--format", "{{.ID}}"], null,
            TimeSpan.FromSeconds(15), "SITE_RUNTIME_DISCOVERY_FAILED", token);
        if (listed.StandardOutput.Length >= 65536) throw Invalid();
        var ids = listed.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (ids.Length > 1024) throw Invalid();
        foreach (var id in ids)
        {
            SitePublicationFiles.RequireGeneration(id);
            if (id == verifiedStoppedId) continue;
            var read = await runner.RunAsync("/usr/bin/docker", ["inspect", "--format", "{\"configured\":{{json .HostConfig.PortBindings}},\"actual\":{{json .NetworkSettings.Ports}}}", id],
                null, TimeSpan.FromSeconds(15), "SITE_RUNTIME_DISCOVERY_FAILED", token);
            if (read.StandardOutput.Length >= 65536) throw Invalid();
            using var document = JsonDocument.Parse(read.StandardOutput);
            RequireNoOverlap(plan, ReservedBindings(document.RootElement));
        }
        // Bind all sockets together, with explicit v6only. This catches live host sockets
        // (including dual-stack ones) absent from Docker's configuration. No listen/accept.
        var reservations = new List<Socket>();
        try
        {
            foreach (var binding in plan.Bindings)
            {
                var address = IPAddress.Parse(binding.Host.Address);
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
                reservations.Add(socket);
                if (address.AddressFamily == AddressFamily.InterNetworkV6) socket.DualMode = false;
                socket.Bind(new IPEndPoint(address, binding.Host.Port));
            }
        }
        catch (SocketException) { throw Invalid(); }
        finally { foreach (var socket in reservations) socket.Dispose(); }
    }

    internal static SiteListener[] ReservedBindings(JsonElement snapshot)
    {
        var reserved = new List<SiteListener>();
        foreach (var kind in new[] { "configured", "actual" })
        {
            var root = snapshot.GetProperty(kind);
            if (root.ValueKind == JsonValueKind.Null) continue;
            var ports = root.EnumerateObject().ToArray();
            if (ports.Length > 4096) throw Invalid();
            foreach (var port in ports.Where(port => port.Name.EndsWith("/tcp", StringComparison.Ordinal)))
            {
                if (port.Value.ValueKind == JsonValueKind.Null) continue;
                foreach (var value in port.Value.EnumerateArray())
                {
                    var hostPort = value.GetProperty("HostPort").GetString();
                    // Empty means a pending dynamic allocation or a routed binding with
                    // no host port. Running dynamic allocations are in the actual snapshot.
                    if (hostPort == "") continue;
                    var numbers = hostPort?.Split('-');
                    if (numbers is null || numbers.Length is < 1 or > 2 ||
                        !int.TryParse(numbers[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first) || first is < 1 or > 65535)
                        throw Invalid();
                    var last = first;
                    if (numbers.Length == 2 && (!int.TryParse(numbers[1], NumberStyles.None, CultureInfo.InvariantCulture, out last) ||
                        last < first || last > 65535 || last - first > 4095)) throw Invalid();
                    var address = value.GetProperty("HostIp").GetString();
                    var addresses = string.IsNullOrEmpty(address) ? new[] { "0.0.0.0", "::" } : new[] { IPAddress.Parse(address).ToString() };
                    for (var number = first; number <= last; number++)
                    foreach (var item in addresses)
                    {
                        reserved.Add(new(item, number));
                        if (reserved.Count > 8192) throw Invalid();
                    }
                }
            }
        }
        return reserved.Distinct().ToArray();
    }

    private static InvalidOperationException Invalid() => new("SITE_RUNTIME_HOST_BINDING_UNAVAILABLE");
}
