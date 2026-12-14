using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsitePublicationCandidate(Guid Id, long Version, string State, TerminalActor Actor, WebsiteRuntimeBinding Runtime);
public interface IWebsitePublicationWorkSource
{
    Task<WebsitePublicationCandidate?> NextAsync(CancellationToken token);
}
public interface IWebsitePublicationPolicySource
{
    Task<WebsitePublicationPolicy> GetWebsitePublicationPolicyAsync(CancellationToken token);
}
public sealed record WebsitePublicationWorkerPolicy(bool Enabled);
public sealed record WebsitePublicationTick(Guid OperationId, string State);

public static class WebsiteJobs
{
    public static bool UsesWebsiteWorkflow(string jobType) => jobType.StartsWith("websites.", StringComparison.Ordinal);
}

/// <summary>One local host's confirmed queue. In-flight jobs can only be inspected; they are never leased for Apply again.</summary>
public sealed class WebsitePublicationJobDispatcher(WebsitePublicationWorkerPolicy workerPolicy, IWebsitePublicationWorkSource queue,
    WebsiteAuthorization authorization, IWebsitePublicationRepository repository, IWebsitePublicationGateway gateway,
    IWebsitePublicationPolicySource policies, WebsitePublicationCertificateStaging? staging = null)
{
    public async Task<WebsitePublicationTick?> TickAsync(CancellationToken token)
    {
        if (!workerPolicy.Enabled) return null;
        var next = await queue.NextAsync(token);
        if (next is null) return null;
        await authorization.RequireAdministratorAsync(next.Actor, token);
        var policy = await policies.GetWebsitePublicationPolicyAsync(token);
        await authorization.RequireAdministratorAsync(next.Actor, token);
        var current = policy.Runtime; var expected = next.Runtime;
        if (current.HostResourceId != expected.HostResourceId || current.ContentRootId != expected.ContentRootId ||
            current.InstanceId != expected.InstanceId || current.TopologySha256 != expected.TopologySha256 ||
            !current.Allocation.SequenceEqual(expected.Allocation)) throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        var execution = new WebsitePublicationExecution(authorization, repository, gateway, policy, staging);
        if (next.State == "Queued")
        {
            var result = await execution.ExecuteConfirmedAsync(next.Actor, next.Id, next.Version, token);
            return new(next.Id, result.State);
        }
        if (next.State is not ("Executing" or "Unknown")) throw WebsitePublicationData.Invalid();
        var observed = await execution.ReconcileAsync(next.Actor, next.Id, token);
        return new(next.Id, observed.Publication?.State ?? "AwaitingReconciliation:" + observed.RootState);
    }
}
