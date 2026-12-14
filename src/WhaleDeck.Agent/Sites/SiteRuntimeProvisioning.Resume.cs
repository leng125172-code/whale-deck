using System.Runtime.Versioning;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

public sealed record SiteRuntimeResumeReceipt(int SchemaVersion, SiteRuntimeResumePlan Plan, string PublicationStamp, string Outcome);
public sealed record SiteRuntimeResumeObservation(string Outcome, SiteRuntimeResumeReceipt? Receipt);

[SupportedOSPlatform("linux")]
public sealed partial class SiteRuntimeProvisioning
{
    private const string ResumeIntent = "resume-intent.json";

    /// <summary>Explicit maintenance only. A durable intent precedes the one Docker start.</summary>
    public async Task<SiteRuntimeResumeReceipt> ResumeStoppedAsync(SiteRuntimeResumePlan confirmed,
        StaticSiteRuntimePlan allocation, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ValidateResumePlan(confirmed); ArgumentNullException.ThrowIfNull(authorize);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true, allowResumeIntent: true);
            await authorize(token); token.ThrowIfCancellationRequested();
            if (_files.Exists(ResumeIntent)) throw new InvalidOperationException("SITE_RUNTIME_RESUME_UNRESOLVED");
            var receiptPath = ResumeReceiptPath(confirmed);
            if (_files.Exists(receiptPath))
            {
                var historical = _files.ReadJson<SiteRuntimeResumeReceipt>(receiptPath);
                RequireResumeReceipt(historical, confirmed, "Completed");
                await VerifyResumedAsync(historical, allocation, authorize, token);
                return historical;
            }
            var current = await PlanStoppedResumeLockedAsync(confirmed.OperationId, allocation, protectedListeners, authorize, token);
            if (current != confirmed) throw new InvalidOperationException("SITE_RUNTIME_RESUME_PLAN_CHANGED");
            var publication = StaticSitePublication.CheckStoppedResumeState(_files, allocation.TopologySha256);
            _files.PrepareResumeReceipts();
            await authorize(token); token.ThrowIfCancellationRequested();
            var intent = new SiteRuntimeResumeReceipt(1, confirmed, publication, "Prepared");
            _files.WriteJson(ResumeIntent, intent);
            // After this point any error remains fenced, even if the command response was lost.
            await authorize(token); token.ThrowIfCancellationRequested();
            var runtime = ResumeRuntime(confirmed, allocation);
            await SiteHostPortGuard.CheckStoppedResumeAsync(_runner, allocation, protectedListeners, runtime, token);
            await authorize(token); token.ThrowIfCancellationRequested();
            await CommandAsync(["start", confirmed.ContainerId], token);
            await VerifyResumedAsync(intent, allocation, authorize, token);
            return CompleteResumeLocked(intent);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    /// <summary>Read-only reconciliation. Never starts a container or removes an intent.</summary>
    public async Task<SiteRuntimeResumeObservation> ObserveResumeAsync(SiteRuntimeResumePlan confirmed,
        StaticSiteRuntimePlan allocation, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ValidateResumePlan(confirmed); ArgumentNullException.ThrowIfNull(authorize);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true, allowResumeIntent: true);
            await authorize(token); token.ThrowIfCancellationRequested();
            var saved = ReadResumeRecord(confirmed);
            if (saved is null) return new("NoRecord", null);
            await VerifyResumedAsync(saved, allocation, authorize, token);
            return new(saved.Outcome == "Completed" ? "Completed" : "RunningVerified", saved);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    /// <summary>Explicitly settles a verified intent without repeating Docker start.</summary>
    public async Task<SiteRuntimeResumeReceipt> ConfirmResumeAsync(SiteRuntimeResumePlan confirmed,
        StaticSiteRuntimePlan allocation, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ValidateResumePlan(confirmed); ArgumentNullException.ThrowIfNull(authorize);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true, allowResumeIntent: true);
            await authorize(token); token.ThrowIfCancellationRequested();
            var saved = ReadResumeRecord(confirmed) ?? throw new InvalidOperationException("SITE_RUNTIME_RESUME_NOT_ATTEMPTED");
            await VerifyResumedAsync(saved, allocation, authorize, token);
            return CompleteResumeLocked(saved);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    private SiteRuntimeResumeReceipt? ReadResumeRecord(SiteRuntimeResumePlan confirmed)
    {
        SiteRuntimeResumeReceipt? intent = null;
        if (_files.Exists(ResumeIntent))
        {
            intent = _files.ReadJson<SiteRuntimeResumeReceipt>(ResumeIntent);
            RequireResumeReceipt(intent, confirmed, "Prepared");
        }
        var path = ResumeReceiptPath(confirmed);
        if (!_files.Exists(path)) return intent;
        var completed = _files.ReadJson<SiteRuntimeResumeReceipt>(path);
        RequireResumeReceipt(completed, confirmed, "Completed");
        if (intent is not null && intent.PublicationStamp != completed.PublicationStamp)
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECORD_CHANGED");
        return completed;
    }

    private async Task VerifyResumedAsync(SiteRuntimeResumeReceipt record, StaticSiteRuntimePlan allocation,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        await authorize(token); token.ThrowIfCancellationRequested();
        var runtime = ResumeRuntime(record.Plan, allocation);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
        ready.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            await authorize(ready.Token); _content!.RequireCurrent();
            if (StaticSitePublication.CheckStoppedResumeState(_files, allocation.TopologySha256) != record.PublicationStamp)
                throw new InvalidOperationException("SITE_RUNTIME_RESUME_PUBLICATION_CHANGED");
            try
            {
                await runtime.CheckIdentityAsync(ready.Token);
                await StaticSitePublication.VerifyResumedStateAsync(_files, runtime, record.PublicationStamp, ready.Token);
                break;
            }
            catch (InvalidOperationException) { await Task.Delay(TimeSpan.FromMilliseconds(100), ready.Token); }
        }
        await authorize(token); token.ThrowIfCancellationRequested();
        _content!.RequireCurrent();
    }

    private DockerStaticSiteRuntime ResumeRuntime(SiteRuntimeResumePlan plan, StaticSiteRuntimePlan allocation)
    {
        if (_content is null || _files.Exists("runtime-intent.json") || _files.Exists("pending.json"))
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_UNRESOLVED");
        var original = _files.ReadJson<SiteRuntimeProvisionReceipt>("runtime-receipt.json");
        if (original.OperationId != plan.OperationId || original.ContainerId != plan.ContainerId || original.NetworkId != plan.NetworkId ||
            original.TopologySha256 != plan.TopologySha256 || allocation.TopologySha256 != plan.TopologySha256 || original.Outcome != "Ready")
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECEIPT_MISMATCH");
        _content.RequireCurrent();
        return Bind(original, allocation);
    }

    private SiteRuntimeResumeReceipt CompleteResumeLocked(SiteRuntimeResumeReceipt record)
    {
        var completed = record with { Outcome = "Completed" };
        var path = ResumeReceiptPath(record.Plan);
        if (_files.Exists(path))
        {
            if (_files.ReadJson<SiteRuntimeResumeReceipt>(path) != completed)
                throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECORD_CHANGED");
        }
        else _files.WriteJson(path, completed);
        if (_files.Exists(ResumeIntent))
        {
            var intent = _files.ReadJson<SiteRuntimeResumeReceipt>(ResumeIntent);
            RequireResumeReceipt(intent, completed.Plan, "Prepared");
            if (intent.PublicationStamp != completed.PublicationStamp) throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECORD_CHANGED");
            // A prior rename may have succeeded before its child-directory fsync failed.
            _files.SyncResumeReceipts();
            _files.Remove(ResumeIntent);
        }
        return completed;
    }

    private static string ResumeReceiptPath(SiteRuntimeResumePlan plan) => "resume-receipts/" + plan.PlanSha256 + ".json";

    private static void ValidateResumePlan(SiteRuntimeResumePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.OperationId == Guid.Empty) throw new InvalidOperationException("SITE_RUNTIME_RESUME_PLAN_INVALID");
        foreach (var value in new[] { plan.ContainerId, plan.NetworkId, plan.TopologySha256, plan.PlanSha256 })
        {
            if (value is null) throw new InvalidOperationException("SITE_RUNTIME_RESUME_PLAN_INVALID");
            SitePublicationFiles.RequireGeneration(value);
        }
    }

    private static void RequireResumeReceipt(SiteRuntimeResumeReceipt record, SiteRuntimeResumePlan plan, string outcome)
    {
        if (record.SchemaVersion != 1 || record.Plan != plan || record.Outcome != outcome)
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_RECORD_CHANGED");
        SitePublicationFiles.RequireGeneration(record.PublicationStamp);
    }
}
