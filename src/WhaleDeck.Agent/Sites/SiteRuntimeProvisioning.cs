using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

public sealed record SiteRuntimeProvisionReceipt(Guid OperationId, string ResourceId, string RequestSha256,
    string TopologySha256, string? NetworkId, string? ContainerId, string Outcome)
{
    // Diagnostics belong to this attempt, never to the durable intent or replay identity.
    [System.Text.Json.Serialization.JsonIgnore]
    public SiteRuntimeCreationFailure? Failure { get; internal init; }
}

// Only a read of an already committed installation can signal this timeout.
internal sealed class RecordedRuntimeTimeout(SiteRuntimeProvisionReceipt receipt, OperationCanceledException cause)
    : OperationCanceledException("SITE_RUNTIME_RECORDED_INSPECTION_TIMEOUT", cause)
{
    internal SiteRuntimeProvisionReceipt Receipt { get; } = receipt;
}

public sealed record SiteRuntimeCreationFailure(string Step, string Kind, long ElapsedMilliseconds)
{
    internal static string Classify(Exception error, CancellationToken stopping) => error switch
    {
        OperationCanceledException when stopping.IsCancellationRequested => "Cancelled",
        OperationCanceledException => "Timeout",
        UnauthorizedAccessException => "Denied",
        IOException => "IO",
        JsonException => "InvalidData",
        System.ComponentModel.Win32Exception => "Process",
        ArgumentException => "InvalidInput",
        _ => "Rejected"
    };
}
public sealed record SiteRuntimeProvisionObservation(string Outcome, bool HasUnresolvedIntent, string? ContainerId, string? NetworkId);
public sealed record SiteRuntimeResumePlan(Guid OperationId, string ContainerId, string NetworkId,
    string TopologySha256, string PlanSha256);

/// <summary>Owned single-host runtime creation. Not registered as an HTTP/RPC capability.</summary>
[SupportedOSPlatform("linux")]
public sealed partial class SiteRuntimeProvisioning
{
    private static readonly string Bootstrap = new('0', 64);
    private readonly RegisteredResource _resource;
    private readonly SitePublicationFiles _files;
    private readonly BoundedProcessRunner _runner;
    private readonly ResourceRegistry _registry;
    private readonly string _imageId;
    private readonly string _user;
    private readonly RegisteredSiteContent? _content;

    public SiteRuntimeProvisioning(BoundedProcessRunner runner, ResourceRegistry registry, string resourceId,
        string approvedImageId, string runtimeUser, RegisteredSiteContent? content = null, bool existingOnly = false)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(registry);
        _resource = registry.Require(resourceId, "site-runtime-create");
        if (_resource.Type != "SiteHost" || _resource.ProtectionLevel != "ControlPlane" || _resource.Path is null ||
            _resource.AllowedActions?.Contains("site-runtime-create", StringComparer.Ordinal) != true ||
            !_resource.AllowedActions.Contains("site-publish", StringComparer.Ordinal) ||
            _resource.ExternalId.Length is < 1 or > 64 || _resource.ExternalId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidOperationException("SITE_RUNTIME_NOT_REGISTERED");
        if (!approvedImageId.StartsWith("sha256:", StringComparison.Ordinal)) throw new ArgumentException("The site image is not immutable.", nameof(approvedImageId));
        SitePublicationFiles.RequireGeneration(approvedImageId[7..]);
        var ids = runtimeUser.Split(':');
        if (ids.Length != 2 || ids.Any(id => !uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number == 0 || number.ToString(CultureInfo.InvariantCulture) != id)) throw new ArgumentException("The site identity is invalid.", nameof(runtimeUser));
        if (ids[0] != SitePublicationFiles.EffectiveUserId.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("The site identity must match the private Agent root owner.", nameof(runtimeUser));
        _runner = runner;
        _registry = registry;
        _files = new(_resource.Path, existingOnly);
        _imageId = approvedImageId;
        _user = runtimeUser;
        _content = content;
        content?.RequireSeparateFrom(registry, _files.Root);
        content?.RequireReadable(runtimeUser);
    }

    public async Task<SiteRuntimeProvisionReceipt> CreateAsync(Guid operationId, StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> revalidateAuthorization, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(allocation);
        ArgumentNullException.ThrowIfNull(protectedListeners);
        ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        if (operationId == Guid.Empty || allocation.Bindings.Count == 0) throw new ArgumentException("The site allocation is invalid.");
        // Validate the trusted protected snapshot, including canonical/literal address rules.
        _ = StaticSiteConfiguration.Create([], protectedListeners);
        SiteHostPortGuard.RequireNoOverlap(allocation, protectedListeners);
        var digest = RequestHash(operationId, allocation);
        await SitePublicationFiles.ProcessGate.WaitAsync(cancellationToken);
        try
        {
            using var locked = _files.Lock();
            await revalidateAuthorization(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _content?.RequireReadable(_user);
            if (_files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            if (_files.Exists("runtime-receipt.json"))
            {
                var receipt = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json");
                if (receipt.OperationId != operationId || receipt.ResourceId != _resource.Id || receipt.RequestSha256 != digest ||
                    receipt.TopologySha256 != allocation.TopologySha256 || receipt.Outcome != "Ready" ||
                    receipt.ContainerId is null || receipt.NetworkId is null) throw new InvalidOperationException("SITE_RUNTIME_REPLAY_MISMATCH");
                await VerifyRecordedRuntimeAsync(
                    async token =>
                    {
                        try { await Bind(receipt, allocation).CheckIdentityAsync(token); }
                        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
                        {
                            throw new RecordedRuntimeTimeout(receipt, error);
                        }
                    },
                    async token =>
                    {
                        await revalidateAuthorization(token);
                        if (_files.Exists("runtime-intent.json") ||
                            _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json") != receipt)
                            throw new InvalidOperationException("SITE_RUNTIME_REPLAY_MISMATCH");
                    }, cancellationToken);
                return receipt;
            }
            if (_files.Exists("state.json") || _files.Exists("current.conf") || _files.Exists("binding.json") || _files.Exists("pending.json"))
                throw new InvalidOperationException("SITE_RUNTIME_EXISTING_STATE");
            await RequireImageAsync(cancellationToken);
            await RequireNamesFreeAsync(cancellationToken);
            using var preflight = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            preflight.CancelAfter(TimeSpan.FromSeconds(60));
            await SiteHostPortGuard.CheckAsync(_runner, allocation, protectedListeners, preflight.Token);
            await revalidateAuthorization(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _content?.RequireReadable(_user);
            // No Docker side effect precedes this durable intent. After this boundary every
            // error stays unresolved; creating another object would risk duplicating it.
            var intent = new SiteRuntimeProvisionReceipt(operationId, _resource.Id, digest, allocation.TopologySha256, null, null, "Prepared");
            _files.WriteJson("runtime-intent.json", intent);
            var step = "initialize";
            var started = Stopwatch.GetTimestamp();
            void Begin(string next)
            {
                step = next;
                started = Stopwatch.GetTimestamp();
            }
            try
            {
                if (_content is null) _files.EnsureContentDirectory();
                var bridge = EmbeddedBridgeScript();
                if (_files.Exists("run-nginx.sh") && _files.Read("run-nginx.sh", 16384) != bridge)
                    throw new InvalidOperationException("SITE_RUNTIME_SCRIPT_CHANGED");
                _files.Write("run-nginx.sh", bridge);
                StaticSitePublication.InitializeLocked(_files, allocation.TopologySha256);
                Begin("create-network");
                var network = await CommandAsync(["network", "create", "--driver", "bridge",
                    "--opt", "com.docker.network.bridge.enable_icc=false", "--opt", "com.docker.network.bridge.host_binding_ipv4=127.0.0.1",
                    "--opt", "com.docker.network.bridge.gateway_mode_ipv4=nat",
                    "--label", "io.whaledeck.protected=true", "--label", "io.whaledeck.site-host.resource=" + _resource.Id,
                    "--label", "io.whaledeck.site-host.provision=" + operationId.ToString("N"), _resource.ExternalId + "-network"], cancellationToken);
                Begin("record-network");
                var networkId = network.StandardOutput.Trim();
                SitePublicationFiles.RequireGeneration(networkId);
                intent = intent with { NetworkId = networkId, Outcome = "NetworkCreated" };
                _files.WriteJson("runtime-intent.json", intent);
                Begin("authorize-create");
                await revalidateAuthorization(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _content?.RequireReadable(_user);
                var create = ContainerArguments(operationId, networkId, allocation);
                Begin("create-container");
                var container = await CommandAsync(create, cancellationToken);
                Begin("record-container");
                var containerId = container.StandardOutput.Trim();
                SitePublicationFiles.RequireGeneration(containerId);
                intent = intent with { ContainerId = containerId, Outcome = "ContainerCreated" };
                _files.WriteJson("runtime-intent.json", intent);
                Begin("authorize-start");
                await revalidateAuthorization(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _content?.RequireReadable(_user);
                Begin("start-container");
                await CommandAsync(["start", containerId], cancellationToken);
                Begin("verify-container");
                var runtime = Bind(intent, allocation);
                await VerifyInitialRuntimeAsync(token => runtime.VerifyAsync(Bootstrap, [], token), async token =>
                {
                    await revalidateAuthorization(token);
                    _content?.RequireReadable(_user);
                    if (_files.Exists("runtime-receipt.json") ||
                        _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-intent.json") != intent)
                        throw new InvalidOperationException("SITE_RUNTIME_REPLAY_MISMATCH");
                }, cancellationToken);
                Begin("record-ready");
                var receipt = intent with { Outcome = "Ready" };
                _files.WriteJson("runtime-receipt.json", receipt);
                _files.Remove("runtime-intent.json");
                return receipt;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return intent with
                {
                    Outcome = "Unknown",
                    Failure = new(step, SiteRuntimeCreationFailure.Classify(error, cancellationToken),
                        (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds)
                };
            }
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    internal async Task RequireReadyReceiptAsync(SiteRuntimeProvisionReceipt expected, CancellationToken token)
    {
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock();
            token.ThrowIfCancellationRequested();
            if (expected.Outcome != "Ready" || expected.Failure is not null || _files.Exists("runtime-intent.json") ||
                _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json") != expected)
                throw new InvalidOperationException("SITE_RUNTIME_REPLAY_MISMATCH");
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    // Only the read-only health check gets a second deadline. Never replay Docker start.
    internal static async Task VerifyInitialRuntimeAsync(Func<CancellationToken, Task> verify,
        Func<CancellationToken, Task> revalidate, CancellationToken token)
    {
        await VerifyRecordedRuntimeAsync(async current =>
        {
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(current);
            ready.CancelAfter(TimeSpan.FromSeconds(15));
            while (true)
            {
                ready.Token.ThrowIfCancellationRequested();
                try { await verify(ready.Token); ready.Token.ThrowIfCancellationRequested(); return; }
                catch (InvalidOperationException) { await Task.Delay(TimeSpan.FromMilliseconds(100), ready.Token); }
            }
        }, revalidate, token);
        await revalidate(token);
        token.ThrowIfCancellationRequested();
    }

    // Both callers hold the installation lock and recheck the original record before retrying.
    internal static async Task VerifyRecordedRuntimeAsync(Func<CancellationToken, Task> inspect,
        Func<CancellationToken, Task> revalidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { await inspect(token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await revalidate(token);
            token.ThrowIfCancellationRequested();
            await inspect(token);
        }
        token.ThrowIfCancellationRequested();
    }

    public async Task<SiteRuntimeProvisionObservation> ObserveAsync(StaticSiteRuntimePlan allocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(allocation);
        await SitePublicationFiles.ProcessGate.WaitAsync(cancellationToken);
        try
        {
            using var locked = _files.Lock();
            if (_files.Exists("runtime-intent.json"))
            {
                var pending = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-intent.json");
                return new("Unknown", true, pending.ContainerId, pending.NetworkId);
            }
            if (!_files.Exists("runtime-receipt.json")) return new("Absent", false, null, null);
            var receipt = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json");
            try
            {
                if (receipt.ResourceId != _resource.Id || receipt.TopologySha256 != allocation.TopologySha256 || receipt.Outcome != "Ready")
                    throw new InvalidOperationException();
                await Bind(receipt, allocation).CheckIdentityAsync(cancellationToken);
                return new("Ready", false, receipt.ContainerId, receipt.NetworkId);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or JsonException)
            {
                return new("Unknown", false, receipt.ContainerId, receipt.NetworkId);
            }
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    public DockerStaticSiteRuntime Bind(SiteRuntimeProvisionReceipt receipt, StaticSiteRuntimePlan allocation)
    {
        if (receipt.ResourceId != _resource.Id || receipt.TopologySha256 != allocation.TopologySha256 ||
            receipt.ContainerId is null || receipt.NetworkId is null || receipt.OperationId == Guid.Empty ||
            receipt.RequestSha256 != RequestHash(receipt.OperationId, allocation))
            throw new InvalidOperationException("SITE_RUNTIME_ALLOCATION_MISMATCH");
        return new(_runner, _registry, _resource.Id, receipt.ContainerId, _imageId, allocation.TopologySha256, _user,
            SiteRuntimeBridge.Create(receipt.OperationId, receipt.NetworkId, allocation), _content);
    }

    /// <summary>Explicit operator planning only. Does not create/start/adopt a Docker object.</summary>
    public async Task<SiteRuntimeResumePlan> PlanStoppedResumeAsync(Guid operationId, StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        if (_content is null || operationId == Guid.Empty) throw new InvalidOperationException("SITE_RUNTIME_RESUME_NOT_REGISTERED");
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true);
            return await PlanStoppedResumeLockedAsync(operationId, allocation, protectedListeners, authorize, token);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    private async Task<SiteRuntimeResumePlan> PlanStoppedResumeLockedAsync(Guid operationId, StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (_content is null || operationId == Guid.Empty) throw new InvalidOperationException("SITE_RUNTIME_RESUME_NOT_REGISTERED");
        await authorize(token); token.ThrowIfCancellationRequested();
        if (_files.Exists("runtime-intent.json") || _files.Exists("pending.json"))
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_UNRESOLVED");
        var receipt = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json");
        if (receipt.OperationId != operationId || receipt.Outcome != "Ready")
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECEIPT_MISMATCH");
        var publication = StaticSitePublication.CheckStoppedResumeState(_files, allocation.TopologySha256);
        var runtime = Bind(receipt, allocation);
        var stopped = await runtime.StoppedIdentityStampAsync(token);
        await SiteHostPortGuard.CheckStoppedResumeAsync(_runner, allocation, protectedListeners, runtime, token);
        var state = _files.Read("state.json", 256 * 1024);
        var current = _files.Read("current.conf", 256 * 1024);
        var stamp = Hash(JsonSerializer.Serialize(new { receipt, stopped, state, current, publication, protectedListeners,
            content = _content.Fingerprint, image = _imageId, user = _user }));
        await authorize(token); token.ThrowIfCancellationRequested(); _content.RequireCurrent();
        return new(operationId, receipt.ContainerId!, receipt.NetworkId!, allocation.TopologySha256, stamp);
    }

    /// <summary>Installed server configuration only; never creates or adopts a runtime or a private content fallback.</summary>
    public async Task<RegisteredWebsitePublicationGateway> OpenRegisteredPublicationAsync(StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, Func<WebsitePublicationDispatch, CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(allocation); ArgumentNullException.ThrowIfNull(protectedListeners);
        ArgumentNullException.ThrowIfNull(authorize);
        if (_content is null) throw new InvalidOperationException("WEBSITE_PUBLICATION_REGISTERED_CONTENT_REQUIRED");
        var reserved = protectedListeners.Take(129).ToArray();
        _ = StaticSiteConfiguration.Create([], reserved);
        SiteHostPortGuard.RequireNoOverlap(allocation, reserved);
        _content.RequireReadable(_user);
        DockerStaticSiteRuntime runtime;
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock();
            if (_files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            var receipt = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json");
            if (receipt.Outcome != "Ready") throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            runtime = Bind(receipt, allocation);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
        await runtime.CheckIdentityAsync(token); token.ThrowIfCancellationRequested(); _content.RequireReadable(_user);
        var binding = WebsiteRuntimeBinding.Create(_resource.Id, "whaledeck.files.sites", runtime.InstanceId,
            allocation.TopologySha256, allocation.Bindings.Select(item => item.Host).ToArray());
        return new(_files.Root, runtime, _content, _user, new(binding, reserved, supportsTls: true, supportsTransferLimits: true, supportsHttpsRedirect: true), authorize);
    }

    internal static string EmbeddedBridgeScript()
    {
        using var stream = typeof(SiteRuntimeProvisioning).Assembly.GetManifestResourceStream("WhaleDeck.SiteHost.RunNginx") ?? throw new InvalidOperationException();
        if (stream.Length > 16384) throw new InvalidOperationException();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return reader.ReadToEnd();
    }

    private string[] ContainerArguments(Guid operationId, string networkId, StaticSiteRuntimePlan plan)
    {
        var arguments = new List<string> { "create", "--name", _resource.ExternalId,
            "--label", "io.whaledeck.protected=true", "--label", "io.whaledeck.site-host.resource=" + _resource.Id,
            "--label", "io.whaledeck.site-host.provision=" + operationId.ToString("N"),
            "--network", networkId, "--read-only", "--user", _user, "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "--pids-limit", "64", "--memory", "128m", "--cpus", "0.5", "--no-healthcheck", "--restart", "unless-stopped",
            "--log-driver", "local", "--log-opt", "max-size=1m", "--log-opt", "max-file=1", "--log-opt", "compress=false",
            "--tmpfs", "/tmp:rw,noexec,nosuid,size=16m,mode=1777", "--mount", "type=bind," + Csv("src=" + _files.Root) + ",dst=/runtime,readonly",
            "--mount", "type=bind," + Csv("src=" + (_content?.Path ?? Path.Combine(_files.Root, "content"))) + ",dst=/srv/whaledeck/sites,readonly" };
        if (_content is not null) arguments.AddRange(["--label", "io.whaledeck.site-host.content=" + _content.Fingerprint]);
        foreach (var binding in plan.Bindings)
        {
            var address = binding.Host.Address.Contains(':', StringComparison.Ordinal) ? "[" + binding.Host.Address + "]" : binding.Host.Address;
            arguments.Add("--publish");
            arguments.Add(address + ":" + binding.Host.Port.ToString(CultureInfo.InvariantCulture) + ":" + binding.ContainerPort.ToString(CultureInfo.InvariantCulture) + "/tcp");
        }
        arguments.AddRange(["--entrypoint", "/bin/sh", _imageId, "/runtime/run-nginx.sh", "--managed-runtime"]);
        return arguments.ToArray();
    }

    private string RequestHash(Guid operationId, StaticSiteRuntimePlan allocation)
    {
        _content?.RequireReadable(_user);
        var legacy = string.Join('\n', operationId.ToString("N"), _resource.Id, _files.Root, _imageId, _user,
            allocation.TopologySha256, Hash(EmbeddedBridgeScript()));
        return Hash(_content is null ? legacy : legacy + "\nregistered-content-v1:" + _content.Fingerprint);
    }

    private async Task RequireNamesFreeAsync(CancellationToken token)
    {
        foreach (var command in new[] { new[] { "ps", "-a", "--format", "{{.Names}}" }, new[] { "network", "ls", "--format", "{{.Name}}" } })
        {
            var result = await CommandAsync(command, token);
            if (result.StandardOutput.Length >= 65536) throw new InvalidOperationException("SITE_RUNTIME_DISCOVERY_FAILED");
            if (result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(name => name == _resource.ExternalId || name == _resource.ExternalId + "-network"))
                throw new InvalidOperationException("SITE_RUNTIME_NAME_OCCUPIED");
        }
    }

    private async Task RequireImageAsync(CancellationToken token)
    {
        var result = await CommandAsync(["image", "inspect", _imageId], token);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var image = document.RootElement.EnumerateArray().Single();
        if (image.GetProperty("Id").GetString() != _imageId || !NativeImagePlatform.Matches(image.GetProperty("Os").GetString(), image.GetProperty("Architecture").GetString()))
            throw new InvalidOperationException("SITE_RUNTIME_IMAGE_UNAVAILABLE");
    }

    // On a cold installation Docker can store the container before returning its ID.
    // Wait for this single create. Never repeat it after the durable intent has been written.
    internal static TimeSpan CommandTimeout(string[] arguments) =>
        TimeSpan.FromSeconds(arguments is ["create", ..] ? 60 : 15);

    private Task<ProcessResult> CommandAsync(string[] arguments, CancellationToken token) =>
        _runner.RunAsync("/usr/bin/docker", arguments, null, CommandTimeout(arguments), "SITE_RUNTIME_PROVISION_COMMAND_FAILED", token);
    internal static string Csv(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
