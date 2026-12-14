using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

public sealed record SiteRuntimeTlsProbe(Guid CertificateId, long CertificateVersion, string PublicSha256);
public sealed record SiteRuntimeProbe(int Port, string Host,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SiteRuntimeTlsProbe? Tls = null);
public sealed record SitePublicationReceipt(Guid OperationId, string InstanceId, string PreviousGeneration,
    string TargetGeneration, string TopologySha256, string Outcome, string? FailureCode = null);
public sealed record SitePublicationObservation(string CurrentGeneration, bool HasUnresolvedIntent, string RuntimeMatch);

/// <summary>Only an installed, identity-bound runtime may implement this interface.</summary>
public interface IStaticSitePublicationRuntime
{
    string InstanceId { get; }
    string TopologySha256 { get; }
    Task CheckIdentityAsync(CancellationToken cancellationToken);
    Task ValidateAsync(string generation, CancellationToken cancellationToken);
    Task ReloadAsync(CancellationToken cancellationToken);
    Task VerifyAsync(string generation, IReadOnlyList<SiteRuntimeProbe> probes, CancellationToken cancellationToken);
}

public interface IStaticSiteTlsPublicationRuntime
{
    Task ValidateTlsPlanAsync(StaticSiteRuntimePlan plan, CancellationToken token);
}

/// <summary>
/// Fixed-runtime configuration transactions. Not registered as an RPC or public publishing service.
/// Crashes with a persisted intent fence all further writes; observation never repeats root work.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class StaticSitePublication
{
    private const string Bootstrap = "0000000000000000000000000000000000000000000000000000000000000000";
    private readonly SitePublicationFiles _files;
    private readonly IStaticSitePublicationRuntime _runtime;

    public StaticSitePublication(string registeredRoot, IStaticSitePublicationRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        SitePublicationFiles.RequireGeneration(runtime.TopologySha256);
        if (runtime.InstanceId.Length != 64 || runtime.InstanceId.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new ArgumentException("The site runtime identity is invalid.", nameof(runtime));
        _files = new(registeredRoot);
        _runtime = runtime;
        SitePublicationFiles.ProcessGate.Wait();
        try
        {
            using var locked = _files.Lock();
            if (_files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            var binding = new SiteBinding(runtime.InstanceId, runtime.TopologySha256);
            if (_files.Exists("binding.json"))
            {
                if (_files.ReadJson<SiteBinding>("binding.json") != binding)
                    throw new InvalidOperationException("SITE_PUBLICATION_INSTANCE_CHANGED");
            }
            else
            {
                if (_files.ReadJson<SiteManifest>("state.json").Generation != Bootstrap || _files.Exists("pending.json"))
                    throw new InvalidOperationException("SITE_PUBLICATION_BINDING_MISSING");
                _files.WriteJson("binding.json", binding);
            }
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    /// <summary>Installation-only initialization, before the owned runtime is started.</summary>
    public static void Initialize(string registeredRoot, string topologySha256)
    {
        SitePublicationFiles.RequireGeneration(topologySha256);
        var files = new SitePublicationFiles(registeredRoot);
        SitePublicationFiles.ProcessGate.Wait();
        try
        {
            using var locked = files.Lock();
            InitializeLocked(files, topologySha256);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    internal static void InitializeLocked(SitePublicationFiles files, string topologySha256)
    {
        if (files.Exists("state.json") || files.Exists("current.conf") || files.Exists("pending.json"))
            throw new InvalidOperationException("SITE_PUBLICATION_ALREADY_INITIALIZED");
        files.EnsureGeneration(Bootstrap);
        files.Write("generations/" + Bootstrap + "/sites.conf", StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([], [])));
        var manifest = new SiteManifest(Bootstrap, topologySha256, Hash(files.Read("generations/" + Bootstrap + "/sites.conf")), []);
        files.WriteJson("generations/" + Bootstrap + "/manifest.json", manifest);
        files.Write("generations/" + Bootstrap + "/nginx.conf", MainConfiguration(Bootstrap));
        files.Write("current.conf", MainConfiguration(Bootstrap));
        files.WriteJson("state.json", manifest);
    }

    public async Task<SitePublicationReceipt> PublishAsync(Guid operationId, string expectedGeneration,
        StaticSiteRuntimePlan plan, Func<CancellationToken, Task> revalidateAuthorization, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        SitePublicationFiles.RequireGeneration(expectedGeneration);
        if (operationId == Guid.Empty) throw new ArgumentException("The publication operation is invalid.", nameof(operationId));
        await SitePublicationFiles.ProcessGate.WaitAsync(cancellationToken);
        try
        {
            using var locked = _files.Lock();
            await revalidateAuthorization(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED");
            if (_files.Exists("pending.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
            if (plan.TopologySha256 != _runtime.TopologySha256) throw new InvalidOperationException("SITE_PUBLICATION_TOPOLOGY_CHANGED");
            var receiptPath = "receipts/" + operationId.ToString("N") + ".json";
            if (_files.Exists(receiptPath))
            {
                var receipt = _files.ReadJson<SitePublicationReceipt>(receiptPath);
                if (receipt.OperationId != operationId || receipt.InstanceId != _runtime.InstanceId ||
                    receipt.PreviousGeneration != expectedGeneration || receipt.TargetGeneration != plan.Generation ||
                    receipt.TopologySha256 != plan.TopologySha256 || receipt.Outcome is not ("Applied" or "Restored"))
                    throw new InvalidOperationException("SITE_PUBLICATION_REPLAY_MISMATCH");
                return receipt;
            }
            var previous = ReadCurrent();
            if (previous.Generation != expectedGeneration) throw new InvalidOperationException("SITE_PUBLICATION_STALE");
            await ValidateTlsPlan(plan, cancellationToken);
            var target = new SiteManifest(plan.Generation, plan.TopologySha256, Hash(plan.Include), Probes(plan));
            _files.RequireReceiptCapacity();
            WriteCandidate(plan, target);
            await _runtime.ValidateAsync(plan.Generation, cancellationToken);
            await revalidateAuthorization(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CheckManifest(target);
            await _runtime.CheckIdentityAsync(cancellationToken);
            await ValidateTlsPlan(plan, cancellationToken);
            // The intent reaches stable storage before the first live configuration change.
            var intent = new SiteIntent(operationId, _runtime.InstanceId, previous, target);
            _files.WriteJson("pending.json", intent);
            var outcome = "Applied";
            try
            {
                _files.Write("current.conf", MainConfiguration(target.Generation));
                await _runtime.ReloadAsync(cancellationToken);
                await _runtime.VerifyAsync(target.Generation, target.Probes, cancellationToken);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                intent = intent with { FailureCode = FailureCode(error, cancellationToken) };
                // This bounded restoration is scoped to this exact configuration transaction.
                // No caller cancellation can interrupt it halfway, and no dev package is rolled back.
                using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    _files.WriteJson("pending.json", intent);
                    CheckManifest(previous);
                    await _runtime.CheckIdentityAsync(recovery.Token);
                    if (_files.Read("current.conf") != MainConfiguration(target.Generation)) throw new InvalidOperationException();
                    _files.Write("current.conf", MainConfiguration(previous.Generation));
                    await _runtime.ReloadAsync(recovery.Token);
                    await _runtime.VerifyAsync(previous.Generation, previous.Probes, recovery.Token);
                    outcome = "Restored";
                }
                catch (Exception recoveryError) when (recoveryError is IOException or InvalidOperationException or OperationCanceledException)
                {
                    // Keep pending.json. A retry, even of the same operation, must not reapply it.
                    return Receipt(intent, "Unknown");
                }
            }
            // Receipt/state persistence failures leave the durable intent in place. They must
            // never be mistaken for a reload failure, or rewrite an already-issued receipt.
            return Finish(intent, outcome);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    public async Task<SitePublicationObservation> ObserveAsync(CancellationToken cancellationToken)
    {
        await SitePublicationFiles.ProcessGate.WaitAsync(cancellationToken);
        try
        {
            using var locked = _files.Lock();
            if (_files.Exists("pending.json"))
            {
                var intent = _files.ReadJson<SiteIntent>("pending.json");
                CheckManifest(intent.Previous);
                CheckManifest(intent.Target);
                if (intent.InstanceId != _runtime.InstanceId) return new("unknown", true, "Unknown");
                foreach (var manifest in new[] { intent.Target, intent.Previous })
                {
                    if (_files.Read("current.conf") == MainConfiguration(manifest.Generation) && await MatchesAsync(manifest, cancellationToken))
                        return new(manifest.Generation, true, manifest == intent.Target ? "Target" : "Previous");
                }
                return new("unknown", true, "Unknown");
            }
            var current = ReadCurrent();
            return new(current.Generation, false, await MatchesAsync(current, cancellationToken) ? "Current" : "Unknown");
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    private async Task<bool> MatchesAsync(SiteManifest manifest, CancellationToken token)
    {
        try { await _runtime.VerifyAsync(manifest.Generation, manifest.Probes, token); return true; }
        catch (Exception error) when (error is IOException or InvalidOperationException) { return false; }
    }

    private SiteManifest ReadCurrent()
    {
        var current = _files.ReadJson<SiteManifest>("state.json");
        CheckManifest(current);
        if (current.TopologySha256 != _runtime.TopologySha256 ||
            _files.Read("current.conf") != MainConfiguration(current.Generation))
            throw new InvalidOperationException("SITE_PUBLICATION_STATE_MISMATCH");
        return current;
    }

    private void WriteCandidate(StaticSiteRuntimePlan plan, SiteManifest manifest)
    {
        _files.EnsureGeneration(plan.Generation);
        var prefix = "generations/" + plan.Generation + "/";
        var text = System.Text.Json.JsonSerializer.Serialize(manifest);
        foreach (var (name, content) in new[] { ("sites.conf", plan.Include), ("nginx.conf", MainConfiguration(plan.Generation)), ("manifest.json", text) })
        {
            if (_files.Exists(prefix + name))
            {
                if (_files.Read(prefix + name, 4 * 1024 * 1024) != content) throw new InvalidOperationException("SITE_PUBLICATION_ARTIFACT_CHANGED");
            }
            else _files.Write(prefix + name, content);
        }
    }

    private SitePublicationReceipt Finish(SiteIntent intent, string outcome)
    {
        var receipt = Receipt(intent, outcome);
        _files.WriteJson("receipts/" + intent.OperationId.ToString("N") + ".json", receipt);
        _files.WriteJson("state.json", outcome == "Applied" ? intent.Target : intent.Previous);
        _files.Remove("pending.json");
        return receipt;
    }

    private static SitePublicationReceipt Receipt(SiteIntent intent, string outcome) =>
        new(intent.OperationId, intent.InstanceId, intent.Previous.Generation, intent.Target.Generation, intent.Target.TopologySha256, outcome, intent.FailureCode);

    private static string FailureCode(Exception error, CancellationToken token) => error switch
    {
        OperationCanceledException => token.IsCancellationRequested ? "SITE_PUBLICATION_CANCELLED" : "SITE_RUNTIME_READINESS_TIMEOUT",
        InvalidOperationException { Message: "SITE_RUNTIME_HOST_HTTP_UNAVAILABLE" } => "SITE_RUNTIME_HOST_HTTP_UNAVAILABLE",
        InvalidOperationException { Message: "SITE_RUNTIME_HOST_HTTP_UNCONFIRMED" } => "SITE_RUNTIME_HOST_HTTP_UNCONFIRMED",
        InvalidOperationException { Message: "SITE_RUNTIME_IDENTITY_UNSAFE" } => "SITE_RUNTIME_IDENTITY_UNSAFE",
        _ => "SITE_PUBLICATION_RUNTIME_FAILED"
    };

    internal static SiteRuntimeProbe[] Probes(StaticSiteRuntimePlan plan) => plan.ContainerConfiguration.Sites
        .SelectMany(site => site.Listeners.Select(socket =>
        {
            var host = plan.Bindings.Single(binding => binding.ContainerPort == socket.Port).Host;
            var selected = plan.TlsReferences?.SingleOrDefault(reference => reference.SiteId == site.Id && reference.Selection.Listeners.Contains(host))?.Selection;
            return new SiteRuntimeProbe(socket.Port, site.Hostnames.Count == 0 ? "whaledeck-default.invalid" : site.Hostnames[0],
                selected is null ? null : new(selected.CertificateId, selected.CertificateVersion, selected.PublicSha256));
        })).ToArray();

    private Task ValidateTlsPlan(StaticSiteRuntimePlan plan, CancellationToken token) => plan.TlsReferences is null
        ? Task.CompletedTask : _runtime is IStaticSiteTlsPublicationRuntime tls ? tls.ValidateTlsPlanAsync(plan, token)
            : throw new InvalidOperationException("SITE_RUNTIME_TLS_UNAVAILABLE");

    internal static string CheckStoppedResumeState(SitePublicationFiles files, string topology)
    {
        var value = files.ReadJson<SiteManifest>("state.json");
        CheckManifest(files, value);
        if (value.TopologySha256 != topology || files.Read("current.conf") != MainConfiguration(value.Generation))
            throw new InvalidOperationException("SITE_PUBLICATION_STATE_MISMATCH");
        return Hash(System.Text.Json.JsonSerializer.Serialize(value));
    }

    internal static void RequireCertificateStageState(SitePublicationFiles files, string previousGeneration, string topology)
    {
        if (files.Exists("pending.json") || files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
        var current = files.ReadJson<SiteManifest>("state.json");
        CheckManifest(files, current);
        if (current.Generation != previousGeneration || current.TopologySha256 != topology ||
            files.Read("current.conf") != MainConfiguration(previousGeneration)) throw new InvalidOperationException("SITE_PUBLICATION_STALE");
    }

    internal static async Task VerifyResumedStateAsync(SitePublicationFiles files, DockerStaticSiteRuntime runtime,
        string expectedState, CancellationToken token)
    {
        if (CheckStoppedResumeState(files, runtime.TopologySha256) != expectedState)
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_PUBLICATION_CHANGED");
        var current = files.ReadJson<SiteManifest>("state.json");
        await runtime.ValidateAsync(current.Generation, token);
        await runtime.VerifyAsync(current.Generation, current.Probes, token);
    }

    private void CheckManifest(SiteManifest value) => CheckManifest(_files, value);

    private static void CheckManifest(SitePublicationFiles files, SiteManifest value)
    {
        SitePublicationFiles.RequireGeneration(value.Generation);
        SitePublicationFiles.RequireGeneration(value.TopologySha256);
        SitePublicationFiles.RequireGeneration(value.IncludeSha256);
        if (Hash(files.Read("generations/" + value.Generation + "/sites.conf", 4 * 1024 * 1024)) != value.IncludeSha256 ||
            files.Read("generations/" + value.Generation + "/nginx.conf") != MainConfiguration(value.Generation))
            throw new InvalidOperationException("SITE_PUBLICATION_ARTIFACT_CHANGED");
        if (value.Probes is null || value.Probes.Length > 256 || value.Probes.Any(probe => !SiteTlsHealthProbe.ValidProbe(probe)))
            throw new InvalidOperationException("SITE_PUBLICATION_STATE_UNSAFE");
    }

    private static string MainConfiguration(string generation)
    {
        SitePublicationFiles.RequireGeneration(generation);
        return "worker_processes 1;\npid /tmp/nginx.pid;\nerror_log /dev/stderr crit;\nevents { worker_connections 128; }\nhttp {\n" +
            "include /etc/nginx/mime.types;\ndefault_type application/octet-stream;\nserver_tokens off;\n" +
            "client_body_temp_path /tmp/client;\nproxy_temp_path /tmp/proxy;\nfastcgi_temp_path /tmp/fastcgi;\n" +
            "uwsgi_temp_path /tmp/uwsgi;\nscgi_temp_path /tmp/scgi;\nserver { listen 127.0.0.1:19999; access_log off; " +
            "add_header X-WhaleDeck-Site-Generation " + generation + " always; return 204; }\n" +
            "include /runtime/generations/" + generation + "/sites.conf;\n}\n";
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private sealed record SiteBinding(string InstanceId, string TopologySha256);
    private sealed record SiteManifest(string Generation, string TopologySha256, string IncludeSha256, SiteRuntimeProbe[] Probes);
    private sealed record SiteIntent(Guid OperationId, string InstanceId, SiteManifest Previous, SiteManifest Target, string? FailureCode = null);
}
