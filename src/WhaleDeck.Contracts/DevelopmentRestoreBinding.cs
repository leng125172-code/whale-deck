using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class DevelopmentRestoreBinding
{
    public const string Capability = "development.restore.observe";
    public const string Service = "/whaledeck.agent.v1.DevelopmentRestoreService/";
    public const string Observe = Service + "Observe";
    public const int MaximumRequestBytes = 4096;
    public const int MaximumReplyBytes = 512;

    public static bool IsSupported(CapabilitiesResponse caps) =>
        DevelopmentArchiveBinding.IsSupported(caps) && caps.Capabilities.Contains(Capability);

    public static bool IsValid(WorkspaceRestoreObservationRequest value) =>
        value.CalculateSize() <= MaximumRequestBytes && DevelopmentStorageBinding.IsUuid(value.TaskId) &&
        DevelopmentLifecycleBinding.Digest(value.RequestSha256) &&
        value.Verification is { Phase: "verify" } verify && DevelopmentArchiveBinding.IsValid(verify) &&
        value.TaskId != verify.TaskId && value.TaskId != verify.ArchiveId;

    public static string Hash(WorkspaceRestoreObservationRequest value) =>
        Convert.ToHexString(SHA256.HashData(value.ToByteArray()));

    public static string Payload(string expires, string nonce, string method, string hash) =>
        $"whaledeck-development-restore-observe-v1\n{expires}.{nonce}.{method}.{hash}";

    // The host submission is stable across authorized observers. The signed
    // protobuf above additionally binds the current actor and trace.
    private static string Submission(WorkspaceRestoreObservationRequest value)
    {
        if (!IsValid(value)) throw new ArgumentException("WORKSPACE_RESTORE_INVALID");
        using var verify = JsonDocument.Parse(DevelopmentArchiveBinding.HostInput(value.Verification));
        return JsonSerializer.Serialize(new { schemaVersion = 1, taskId = value.TaskId, verification = verify.RootElement });
    }

    public static string SubmissionHash(WorkspaceRestoreObservationRequest value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Submission(value))));

    public static string HostInput(WorkspaceRestoreObservationRequest value)
    {
        using var submission = JsonDocument.Parse(Submission(value));
        return JsonSerializer.Serialize(new { requestSha256 = value.RequestSha256, submission = submission.RootElement });
    }

    public static bool Matches(WorkspaceRestoreObservationRequest request, WorkspaceRestoreObservation reply) =>
        IsValid(request) && reply.CalculateSize() <= MaximumReplyBytes &&
        reply.TaskId == request.TaskId && reply.RequestSha256 == request.RequestSha256 &&
        reply.SubmissionSha256 == SubmissionHash(request) &&
        reply.Status is "Pending" or "Running" or "Interrupted" or "Succeeded" or "Cleaning" or "Cancelled" or "Cleaned";

    public static WorkspaceRestoreObservation Parse(WorkspaceRestoreObservationRequest request, string output)
    {
        if (Encoding.UTF8.GetByteCount(output) > MaximumReplyBytes) throw new FormatException();
        using var doc = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 1 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4) throw new FormatException();
        string Read(string name) => root.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString()! : throw new FormatException();
        var reply = new WorkspaceRestoreObservation
        {
            TaskId = Read("taskId"), RequestSha256 = Read("requestSha256"),
            SubmissionSha256 = Read("submissionSha256"), Status = Read("status")
        };
        return Matches(request, reply) ? reply : throw new FormatException();
    }
}
