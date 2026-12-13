using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>Unregistered is inconclusive; only an immutable receipt fences a delayed operation.</summary>
public sealed record SitePublicationOperationObservation(string State, bool HasUnresolvedIntent, string RuntimeMatch,
    SitePublicationReceipt? Receipt);

public sealed partial class StaticSitePublication
{
    public async Task<SitePublicationOperationObservation> InspectOperationAsync(Guid operationId, string expectedGeneration,
        StaticSiteRuntimePlan plan, CancellationToken token)
    {
        ValidateOperation(operationId, expectedGeneration, plan);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(); RequireRuntimeFence();
            var receipt = ReadOperationReceipt(operationId, expectedGeneration, plan);
            if (_files.Exists("pending.json"))
            {
                var intent = ReadBoundIntent(operationId, expectedGeneration, plan);
                return new(receipt is null ? "Pending" : "PendingReceipt", true, await MatchIntent(intent, token), receipt);
            }
            // Absence here never promises that a queued request cannot still arrive.
            return new(receipt is null ? "Unregistered" : "Settled", false, "NotObserved", receipt);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    /// <summary>
    /// Explicitly accepts one observed outcome. No reload or rollback is performed. A mismatch keeps the fence.
    /// This is an internal primitive until a signed, owner-bound recovery confirmation workflow is registered.
    /// </summary>
    public async Task<SitePublicationReceipt> ConfirmObservedAsync(Guid operationId, string expectedGeneration,
        StaticSiteRuntimePlan plan, string outcome, Func<CancellationToken, Task> revalidateAuthorization, CancellationToken token)
    {
        ValidateOperation(operationId, expectedGeneration, plan); ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        if (outcome is not ("Applied" or "Restored")) throw new ArgumentException("SITE_PUBLICATION_RECOVERY_OUTCOME_INVALID", nameof(outcome));
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock();
            await revalidateAuthorization(token); token.ThrowIfCancellationRequested(); RequireRuntimeFence();
            var receipt = ReadOperationReceipt(operationId, expectedGeneration, plan);
            if (receipt is not null && receipt.Outcome != outcome) throw new InvalidOperationException("SITE_PUBLICATION_PERMANENT_RECEIPT_CONFLICT");
            if (!_files.Exists("pending.json")) return receipt ?? throw new InvalidOperationException("SITE_PUBLICATION_RECOVERY_NOT_PENDING");
            var intent = ReadBoundIntent(operationId, expectedGeneration, plan);
            var selected = outcome == "Applied" ? intent.Target : intent.Previous;
            if (_files.Read("current.conf") != MainConfiguration(selected.Generation)) throw new InvalidOperationException("SITE_PUBLICATION_RECOVERY_OBSERVATION_CHANGED");
            await _runtime.CheckIdentityAsync(token);
            await _runtime.VerifyAsync(selected.Generation, selected.Probes, token);
            await revalidateAuthorization(token); token.ThrowIfCancellationRequested();
            // Re-read every file after the asynchronous identity/HTTP/authorization checks.
            if (JsonSerializer.Serialize(intent) != JsonSerializer.Serialize(ReadBoundIntent(operationId, expectedGeneration, plan)))
                throw new InvalidOperationException("SITE_PUBLICATION_RECOVERY_BINDING_CHANGED");
            if (_files.Read("current.conf") != MainConfiguration(selected.Generation)) throw new InvalidOperationException("SITE_PUBLICATION_RECOVERY_OBSERVATION_CHANGED");
            var current = _files.ReadJson<SiteManifest>("state.json");
            if (!Same(current, intent.Previous) && !Same(current, intent.Target)) throw new InvalidOperationException("SITE_PUBLICATION_STATE_MISMATCH");
            receipt ??= Receipt(intent, outcome);
            if (ReadOperationReceipt(operationId, expectedGeneration, plan) is { } existing)
            { if (existing != receipt) throw new InvalidOperationException("SITE_PUBLICATION_PERMANENT_RECEIPT_CONFLICT"); }
            else { _files.RequireReceiptCapacity(); _files.WriteJson(ReceiptPath(operationId), receipt); }
            // Never rewrite an existing receipt, including one persisted before a crash in Finish.
            if (!Same(current, selected)) _files.WriteJson("state.json", selected);
            _files.Remove("pending.json");
            return receipt;
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    /// <summary>Fences an operation that has no durable intent yet. Started/unknown operations require observation.</summary>
    public async Task<SitePublicationReceipt> DiscardUnstartedAsync(Guid operationId, string expectedGeneration,
        StaticSiteRuntimePlan plan, Func<CancellationToken, Task> revalidateAuthorization, CancellationToken token)
    {
        ValidateOperation(operationId, expectedGeneration, plan); ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock();
            await revalidateAuthorization(token); token.ThrowIfCancellationRequested(); RequireRuntimeFence();
            if (_files.Exists("pending.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
            if (ReadOperationReceipt(operationId, expectedGeneration, plan) is { } receipt) return receipt;
            var current = ReadCurrent();
            if (current.Generation != expectedGeneration) throw new InvalidOperationException("SITE_PUBLICATION_STALE");
            await _runtime.CheckIdentityAsync(token);
            await _runtime.VerifyAsync(current.Generation, current.Probes, token);
            await revalidateAuthorization(token); token.ThrowIfCancellationRequested();
            RequireRuntimeFence();
            if (_files.Exists("pending.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
            if (!Same(current, ReadCurrent())) throw new InvalidOperationException("SITE_PUBLICATION_STATE_MISMATCH");
            _files.RequireReceiptCapacity();
            receipt = new(operationId, _runtime.InstanceId, expectedGeneration, plan.Generation, plan.TopologySha256, "Restored", "SITE_PUBLICATION_DISCARDED");
            _files.WriteJson(ReceiptPath(operationId), receipt);
            return receipt;
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    private void ValidateOperation(Guid id, string generation, StaticSiteRuntimePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan); SitePublicationFiles.RequireGeneration(generation);
        if (id == Guid.Empty) throw new ArgumentException("SITE_PUBLICATION_OPERATION_INVALID", nameof(id));
        if (plan.TopologySha256 != _runtime.TopologySha256) throw new InvalidOperationException("SITE_PUBLICATION_TOPOLOGY_CHANGED");
    }
    private void RequireRuntimeFence()
    { if (_files.Exists("runtime-intent.json")) throw new InvalidOperationException("SITE_RUNTIME_UNRESOLVED"); }
    private SiteIntent ReadBoundIntent(Guid id, string previous, StaticSiteRuntimePlan plan)
    {
        var intent = _files.ReadJson<SiteIntent>("pending.json");
        if (intent.OperationId != id || intent.InstanceId != _runtime.InstanceId || intent.Previous is null || intent.Target is null ||
            intent.Previous.Generation != previous || intent.Target.Generation != plan.Generation ||
            intent.Previous.TopologySha256 != _runtime.TopologySha256 || intent.Target.TopologySha256 != plan.TopologySha256 ||
            intent.Target.IncludeSha256 != Hash(plan.Include) || intent.Target.Probes is null || !intent.Target.Probes.SequenceEqual(Probes(plan)))
            throw new InvalidOperationException("SITE_PUBLICATION_RECOVERY_BINDING_CHANGED");
        CheckManifest(intent.Previous); CheckManifest(intent.Target); return intent;
    }
    private SitePublicationReceipt? ReadOperationReceipt(Guid id, string previous, StaticSiteRuntimePlan plan)
    {
        if (!_files.Exists(ReceiptPath(id))) return null;
        var receipt = _files.ReadJson<SitePublicationReceipt>(ReceiptPath(id));
        if (receipt.OperationId != id || receipt.InstanceId != _runtime.InstanceId || receipt.PreviousGeneration != previous ||
            receipt.TargetGeneration != plan.Generation || receipt.TopologySha256 != plan.TopologySha256 || receipt.Outcome is not ("Applied" or "Restored"))
            throw new InvalidOperationException("SITE_PUBLICATION_REPLAY_MISMATCH");
        return receipt;
    }
    private async Task<string> MatchIntent(SiteIntent intent, CancellationToken token)
    {
        await _runtime.CheckIdentityAsync(token);
        foreach (var pair in new[] { (Manifest: intent.Target, Match: "Target"), (Manifest: intent.Previous, Match: "Previous") })
            if (_files.Read("current.conf") == MainConfiguration(pair.Manifest.Generation) && await MatchesAsync(pair.Manifest, token)) return pair.Match;
        return "Unknown";
    }
    private static string ReceiptPath(Guid id) => "receipts/" + id.ToString("N") + ".json";
    private static bool Same(SiteManifest left, SiteManifest right) => JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
}
