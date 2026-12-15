using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>
/// Executes only fixed nginx/BusyBox commands in an exact registered container. This first
/// component accepts either a networkless fixture or an exact, owned ingress bridge allocation.
/// Public registration and application authorization are separate lifecycle work.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class DockerStaticSiteRuntime : IStaticSitePublicationRuntime, IStaticSiteTlsPublicationRuntime
{
    private readonly BoundedProcessRunner _runner;
    private readonly RegisteredResource _resource;
    private readonly string _imageId;
    private readonly string _root;
    private readonly string _user;
    private readonly SiteRuntimeBridge? _bridge;
    private readonly RegisteredSiteContent? _content;
    private string[]? _approvedEnvironment;
    public string InstanceId { get; }
    public string TopologySha256 { get; }

    public DockerStaticSiteRuntime(BoundedProcessRunner runner, ResourceRegistry registry, string resourceId,
        string containerId, string approvedImageId, string topologySha256, string runtimeUser, SiteRuntimeBridge? bridge = null, RegisteredSiteContent? content = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(registry);
        _resource = registry.Require(resourceId, "site-publish");
        if (_resource.Type != "SiteHost" || _resource.ProtectionLevel != "ControlPlane" ||
            _resource.Path is null || _resource.AllowedActions?.Contains("site-publish", StringComparer.Ordinal) != true ||
            _resource.ExternalId.Length is < 1 or > 128 || _resource.ExternalId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidOperationException("SITE_RUNTIME_NOT_REGISTERED");
        SitePublicationFiles.RequireGeneration(containerId);
        SitePublicationFiles.RequireGeneration(topologySha256);
        if (!approvedImageId.StartsWith("sha256:", StringComparison.Ordinal)) throw new ArgumentException("The site image is not immutable.", nameof(approvedImageId));
        SitePublicationFiles.RequireGeneration(approvedImageId[7..]);
        var ids = runtimeUser.Split(':');
        if (ids.Length != 2 || ids.Any(id => !uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number == 0 || number.ToString(CultureInfo.InvariantCulture) != id))
            throw new ArgumentException("The site runtime must use an explicit non-root identity.", nameof(runtimeUser));
        _runner = runner;
        _root = new SitePublicationFiles(_resource.Path).Root;
        _imageId = approvedImageId;
        _user = runtimeUser;
        if (bridge is not null && bridge.TopologySha256 != topologySha256) throw Unsafe();
        _bridge = bridge;
        _content = content;
        content?.RequireSeparateFrom(registry, _root);
        content?.RequireReadable(runtimeUser);
        InstanceId = containerId;
        TopologySha256 = topologySha256;
    }

    internal async Task<IReadOnlyList<WebsiteVisit>> ReadTrafficAsync(Guid siteId, CancellationToken token)
    {
        var result = await CommandAsync(["logs", "--timestamps", "--tail",
            WebsiteTraffic.LineLimit.ToString(CultureInfo.InvariantCulture), InstanceId], null, token);
        return WebsiteAccessLog.Parse(siteId, result.StandardOutput);
    }

    public Task CheckIdentityAsync(CancellationToken cancellationToken) => CheckIdentityAsync(stopped: false, cancellationToken);

    // Used only by explicit maintenance planning. This never starts a container or
    // treats a stopped instance as a ready publication endpoint.
    internal Task CheckStoppedIdentityAsync(CancellationToken cancellationToken) => CheckIdentityAsync(stopped: true, cancellationToken);

    internal async Task<string> StoppedIdentityStampAsync(CancellationToken token)
    {
        await CheckStoppedIdentityAsync(token);
        var result = await CommandAsync(["inspect", "--format", "{{json .State}}", InstanceId], null, token);
        using var state = JsonDocument.Parse(result.StandardOutput);
        if (!IsCleanlyStopped(state.RootElement)) throw Unsafe();
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(result.StandardOutput)));
    }

    private async Task CheckIdentityAsync(bool stopped, CancellationToken cancellationToken)
    {
        _content?.RequireReadable(_user);
        var result = await CommandAsync(["inspect", InstanceId], null, cancellationToken);
        try
        {
            if (_approvedEnvironment is null)
            {
                var image = await CommandAsync(["image", "inspect", _imageId], null, cancellationToken);
                using var imageDocument = JsonDocument.Parse(image.StandardOutput);
                var actual = imageDocument.RootElement.EnumerateArray().Single();
                if (actual.GetProperty("Id").GetString() != _imageId ||
                    !NativeImagePlatform.Matches(actual.GetProperty("Os").GetString(), actual.GetProperty("Architecture").GetString())) throw Unsafe();
                _approvedEnvironment = StringArray(actual.GetProperty("Config").GetProperty("Env"));
            }
            using var document = JsonDocument.Parse(result.StandardOutput);
            var item = document.RootElement.EnumerateArray().Single();
            var config = item.GetProperty("Config");
            var host = item.GetProperty("HostConfig");
            var labels = config.GetProperty("Labels");
            var mounts = item.GetProperty("Mounts").EnumerateArray().ToArray();
            if (item.GetProperty("Id").GetString() != InstanceId || item.GetProperty("Image").GetString() != _imageId ||
                item.GetProperty("Name").GetString() != "/" + _resource.ExternalId ||
                (stopped ? !IsCleanlyStopped(item.GetProperty("State")) : !item.GetProperty("State").GetProperty("Running").GetBoolean()) ||
                config.GetProperty("User").GetString() != _user ||
                !StringArray(config.GetProperty("Env")).SequenceEqual(_approvedEnvironment) ||
                labels.GetProperty("io.whaledeck.protected").GetString() != "true" ||
                labels.GetProperty("io.whaledeck.site-host.resource").GetString() != _resource.Id ||
                !StringArray(config.GetProperty("Entrypoint")).SequenceEqual(new[] { "/bin/sh" }) ||
                !StringArray(config.GetProperty("Cmd")).SequenceEqual(new[] { "/runtime/run-nginx.sh", "--managed-runtime" }) ||
                !host.GetProperty("ReadonlyRootfs").GetBoolean() || host.GetProperty("Privileged").GetBoolean() ||
                host.GetProperty("PidMode").GetString() is not ("" or null) ||
                host.GetProperty("IpcMode").GetString() != "private" ||
                !StringArray(host.GetProperty("CapDrop")).Contains("ALL", StringComparer.Ordinal) ||
                host.GetProperty("CapAdd").ValueKind == JsonValueKind.Array && host.GetProperty("CapAdd").GetArrayLength() != 0 ||
                StringArray(host.GetProperty("SecurityOpt")) is not ["no-new-privileges"] and not ["no-new-privileges=true"] ||
                host.GetProperty("Devices").ValueKind == JsonValueKind.Array && host.GetProperty("Devices").GetArrayLength() != 0 ||
                host.GetProperty("DeviceRequests").ValueKind == JsonValueKind.Array && host.GetProperty("DeviceRequests").GetArrayLength() != 0 ||
                host.GetProperty("PublishAllPorts").GetBoolean() ||
                host.GetProperty("Memory").GetInt64() is < 33554432 or > 268435456 ||
                host.GetProperty("NanoCpus").GetInt64() is <= 0 or > 1000000000 ||
                host.GetProperty("PidsLimit").GetInt64() is <= 0 or > 128 ||
                mounts.Length != 2 || !Mount(mounts, "/runtime", _root) ||
                !Mount(mounts, "/srv/whaledeck/sites", _content?.Path ?? Path.Combine(_root, "content"))) throw Unsafe();
            if (_content is not null)
            {
                if (!labels.TryGetProperty("io.whaledeck.site-host.content", out var fingerprint) || fingerprint.GetString() != _content.Fingerprint) throw Unsafe();
                if (!stopped)
                {
                    var mounted = await CommandAsync(["exec", InstanceId, "/bin/busybox", "stat", "-c", "%d:%i:%u:%g:%a", "/srv/whaledeck/sites"], null, cancellationToken);
                    _content.RequireMountedIdentity(mounted.StandardOutput);
                    await CommandAsync(["exec", InstanceId, "/bin/busybox", "test", "-r", "/srv/whaledeck/sites"], null, cancellationToken);
                    await CommandAsync(["exec", InstanceId, "/bin/busybox", "test", "-x", "/srv/whaledeck/sites"], null, cancellationToken);
                }
            }
            if (_bridge is null)
            {
                if (host.GetProperty("NetworkMode").GetString() != "none" || host.GetProperty("PortBindings").EnumerateObject().Any()) throw Unsafe();
            }
            else await CheckBridgeAsync(item, stopped, cancellationToken);
            var logging = host.GetProperty("LogConfig");
            var options = logging.GetProperty("Config");
            if (logging.GetProperty("Type").GetString() != "local" ||
                options.GetProperty("max-size").GetString() != "1m" || options.GetProperty("max-file").GetString() != "1" ||
                options.GetProperty("compress").GetString() != "false") throw Unsafe();
            var temporary = host.GetProperty("Tmpfs");
            if (temporary.EnumerateObject().Count() != 1 || !temporary.TryGetProperty("/tmp", out var settings) ||
                settings.GetString() != "rw,noexec,nosuid,size=16m,mode=1777") throw Unsafe();
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw Unsafe();
        }
        if (stopped) return;
        var process = await CommandAsync(["exec", InstanceId, "/bin/busybox", "readlink", "/proc/1/exe"], null, cancellationToken);
        if (process.StandardOutput.Trim() != "/usr/sbin/nginx") throw Unsafe();
    }

    private async Task CheckBridgeAsync(JsonElement container, bool stopped, CancellationToken token)
    {
        var bridge = _bridge ?? throw Unsafe();
        var host = container.GetProperty("HostConfig");
        if (host.GetProperty("NetworkMode").GetString() != bridge.NetworkId || !bridge.MatchesPorts(host.GetProperty("PortBindings")) ||
            (stopped ? !SiteRuntimeBridge.HasNoPublishedPorts(container.GetProperty("NetworkSettings").GetProperty("Ports")) :
                !bridge.MatchesPorts(container.GetProperty("NetworkSettings").GetProperty("Ports"), ignoreUnpublished: true)) ||
            container.GetProperty("Config").GetProperty("Labels").GetProperty("io.whaledeck.site-host.provision").GetString() != bridge.OperationId.ToString("N") ||
            host.GetProperty("RestartPolicy").GetProperty("Name").GetString() != "unless-stopped") throw Unsafe();
        var networks = container.GetProperty("NetworkSettings").GetProperty("Networks").EnumerateObject().ToArray();
        if (networks.Length != 1 || networks[0].Name != _resource.ExternalId + "-network" ||
            networks[0].Value.GetProperty("NetworkID").GetString() != bridge.NetworkId) throw Unsafe();
        var result = await CommandAsync(["network", "inspect", bridge.NetworkId], null, token);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var network = document.RootElement.EnumerateArray().Single();
        var labels = network.GetProperty("Labels");
        if (network.GetProperty("Id").GetString() != bridge.NetworkId || network.GetProperty("Name").GetString() != _resource.ExternalId + "-network" ||
            network.GetProperty("Driver").GetString() != "bridge" || network.GetProperty("Internal").GetBoolean() ||
            network.GetProperty("Attachable").GetBoolean() || network.GetProperty("Ingress").GetBoolean() ||
            (stopped ? network.GetProperty("Containers").ValueKind != JsonValueKind.Object || network.GetProperty("Containers").EnumerateObject().Any() :
                !SiteRuntimeBridge.HasOnlyOwnedEndpoint(network.GetProperty("Containers"), InstanceId)) ||
            labels.GetProperty("io.whaledeck.protected").GetString() != "true" ||
            labels.GetProperty("io.whaledeck.site-host.resource").GetString() != _resource.Id ||
            labels.GetProperty("io.whaledeck.site-host.provision").GetString() != bridge.OperationId.ToString("N") ||
            network.GetProperty("Options").GetProperty("com.docker.network.bridge.enable_icc").GetString() != "false" ||
            network.GetProperty("Options").GetProperty("com.docker.network.bridge.host_binding_ipv4").GetString() != "127.0.0.1" ||
            network.GetProperty("Options").GetProperty("com.docker.network.bridge.gateway_mode_ipv4").GetString() != "nat" ||
            new SitePublicationFiles(_root, existingOnly: true).Read("run-nginx.sh", 16384) != SiteRuntimeProvisioning.EmbeddedBridgeScript()) throw Unsafe();
    }

    internal static bool IsCleanlyStopped(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object || !state.TryGetProperty("Status", out var status) ||
            status.ValueKind != JsonValueKind.String || status.GetString() != "exited") return false;
        foreach (var name in new[] { "Running", "Paused", "Restarting", "OOMKilled", "Dead" })
            if (!state.TryGetProperty(name, out var flag) || flag.ValueKind != JsonValueKind.False) return false;
        foreach (var name in new[] { "Pid", "ExitCode" })
            if (!state.TryGetProperty(name, out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out var value) || value != 0) return false;
        return state.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.String && error.GetString() == "" &&
            state.TryGetProperty("StartedAt", out var started) && started.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(started.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) && start > DateTimeOffset.UnixEpoch &&
            state.TryGetProperty("FinishedAt", out var finished) && finished.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(finished.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var finish) && finish >= start;
    }

    public async Task ValidateAsync(string generation, CancellationToken cancellationToken)
    {
        SitePublicationFiles.RequireGeneration(generation);
        await CheckIdentityAsync(cancellationToken);
        // Native diagnostics are captured inside the Agent, never logged or returned to the browser.
        await CommandAsync(["exec", InstanceId, "/usr/sbin/nginx", "-t", "-c", "/runtime/generations/" + generation + "/nginx.conf"], null, cancellationToken);
    }

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await CheckIdentityAsync(cancellationToken);
        // PID 1 was verified above. Signal it inside the container namespace, without
        // reading a PID file or setting Docker's durable HasBeenManuallyStopped flag.
        await CommandAsync(["exec", InstanceId, "/bin/busybox", "kill", "-HUP", "1"], null, cancellationToken);
    }

    public async Task VerifyAsync(string generation, IReadOnlyList<SiteRuntimeProbe> probes, CancellationToken cancellationToken)
    {
        SitePublicationFiles.RequireGeneration(generation);
        ArgumentNullException.ThrowIfNull(probes);
        if (probes.Count > 256 || probes.Any(probe => !SiteTlsHealthProbe.ValidProbe(probe))) throw Unsafe();
        await CheckIdentityAsync(cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        // The health listener exists even after the last public site has been removed.
        foreach (var probe in new[] { new SiteRuntimeProbe(19999, "localhost") }.Concat(probes))
        {
            if (probe.Port != 19999 && probe.Port is < 20000 or > 20127 || probe.Host.Length is < 1 or > 255 ||
                probe.Host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-' and not ':' and not '[' and not ']')) throw Unsafe();
            var matched = false;
            if (probe.Tls is not null)
            {
                await VerifyTlsProbeAsync(generation, probe, deadline.Token);
                continue;
            }
            for (var attempt = 0; attempt < 30; attempt++)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var response = await CommandAsync(["exec", "-i", InstanceId, "/bin/busybox", "nc", "-w", "2", "127.0.0.1", probe.Port.ToString(CultureInfo.InvariantCulture)],
                    "HEAD / HTTP/1.0\r\nHost: " + probe.Host + "\r\nConnection: close\r\n\r\n", deadline.Token);
                var lines = response.StandardOutput.Split("\r\n", StringSplitOptions.None);
                if (lines.Length > 1 && lines[0].StartsWith("HTTP/1.", StringComparison.Ordinal) &&
                    lines.Contains("X-WhaleDeck-Site-Generation: " + generation, StringComparer.Ordinal)) { matched = true; break; }
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
            if (!matched) throw new InvalidOperationException("SITE_RUNTIME_GENERATION_UNCONFIRMED");
        }
        if (_bridge is not null) await SiteHostHttpProbe.VerifyAsync(_bridge, generation, probes, new SitePublicationFiles(_root, existingOnly: true), deadline.Token);
    }

    private async Task<ProcessResult> CommandAsync(string[] arguments, string? input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input is null)
            return await _runner.RunAsync("/usr/bin/docker", arguments, null, TimeSpan.FromSeconds(15), "SITE_RUNTIME_COMMAND_FAILED", token);
        // Observe/cancel the input pump as well as the process. Cancellation while writing a
        // probe must close stdin and reap the Docker client, including before WaitForExit.
        var bytes = Encoding.UTF8.GetBytes(input);
        var result = await BoundedProcessRunner.RunWithInputAsync("/usr/bin/docker", arguments,
            async (stream, cancellation) => await stream.WriteAsync(bytes, cancellation), TimeSpan.FromSeconds(15), token);
        if (result.ExitCode != 0) throw new InvalidOperationException("SITE_RUNTIME_COMMAND_FAILED");
        return result;
    }

    private static bool Mount(JsonElement[] mounts, string destination, string source) => mounts.Any(mount =>
        mount.GetProperty("Destination").GetString() == destination && mount.GetProperty("Source").GetString() == source &&
        mount.GetProperty("Type").GetString() == "bind" && !mount.GetProperty("RW").GetBoolean());
    private static string[] StringArray(JsonElement value) => value.ValueKind == JsonValueKind.Null ? [] :
        value.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
    private static InvalidOperationException Unsafe() => new("SITE_RUNTIME_IDENTITY_UNSAFE");
}
