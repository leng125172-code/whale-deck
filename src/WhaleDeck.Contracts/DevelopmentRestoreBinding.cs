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
    public const string CleanupCapability = "development.restore.cleanup";
    public const string CommandCapability = "development.restore.execute";
    public const string Submit = Service + "Submit";
    public const string Run = Service + "Run";
    public const string Recover = Service + "Recover";
    public const string Cancel = Service + "Cancel";
    public const string Cleanup = Service + "Cleanup";
    public const string Release = Service + "Release";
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

    public static bool IsCommand(string method, WorkspaceRestoreCommand value) =>
        value.CalculateSize() <= MaximumRequestBytes && DevelopmentStorageBinding.IsUuid(value.TaskId) &&
        value.Verification is { Phase: "verify" } verify && DevelopmentArchiveBinding.IsValid(verify) &&
        value.TaskId != verify.TaskId && value.TaskId != verify.ArchiveId &&
        (method == Submit ? value.RequestSha256.Length == 0 :
            method is Run or Recover or Cancel or Cleanup or Release && DevelopmentLifecycleBinding.Digest(value.RequestSha256));

    public static string CommandPayload(string expires, string nonce, string method, string hash) =>
        $"whaledeck-development-restore-command-v1\n{expires}.{nonce}.{method}.{hash}";

    public static string CommandHash(WorkspaceRestoreCommand value) =>
        Convert.ToHexString(SHA256.HashData(value.ToByteArray()));

    public static string ActionName(string method) => method switch
    {
        Submit => "submit", Run => "run", Recover => "recover",
        Cancel => "cancel", Cleanup => "cleanup", Release => "release",
        _ => throw new ArgumentException("WORKSPACE_RESTORE_INVALID")
    };

    public static string CommandInput(string method, WorkspaceRestoreCommand value)
    {
        if (!IsCommand(method, value)) throw new ArgumentException("WORKSPACE_RESTORE_INVALID");
        using var doc = JsonDocument.Parse(Submission(value.TaskId, value.Verification));
        var submission = doc.RootElement;
        return method == Submit ? JsonSerializer.Serialize(new { submission }) :
            JsonSerializer.Serialize(new { requestSha256 = value.RequestSha256, submission });
    }

    public static bool MatchesCommand(string method, WorkspaceRestoreCommand value, WorkspaceRestoreReceipt reply) =>
        IsCommand(method, value) && reply.CalculateSize() <= MaximumReplyBytes && reply.Action == ActionName(method) &&
        reply.TaskId == value.TaskId && DevelopmentLifecycleBinding.Digest(reply.RequestSha256) &&
        (method == Submit || value.RequestSha256 == reply.RequestSha256) &&
        reply.SubmissionSha256 == Convert.ToHexStringLower(SHA256.HashData(
            Encoding.ASCII.GetBytes(Submission(value.TaskId, value.Verification))));

    public static WorkspaceRestoreReceipt ParseCommand(string method, WorkspaceRestoreCommand value, string output)
    {
        if (Encoding.UTF8.GetByteCount(output) > MaximumReplyBytes) throw new FormatException();
        using var doc = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 1 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4) throw new FormatException();
        string Read(string name) => root.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString()! : throw new FormatException();
        var reply = new WorkspaceRestoreReceipt
        {
            TaskId = Read("taskId"), RequestSha256 = Read("requestSha256"),
            SubmissionSha256 = Read("submissionSha256"), Action = Read("action")
        };
        return MatchesCommand(method, value, reply) ? reply : throw new FormatException();
    }

    // The host submission is stable across authorized observers. The signed
    // protobuf above additionally binds the current actor and trace.
    private static string Submission(WorkspaceRestoreObservationRequest value)
    {
        if (!IsValid(value)) throw new ArgumentException("WORKSPACE_RESTORE_INVALID");
        return Submission(value.TaskId, value.Verification);
    }

    private static string Submission(string taskId, WorkspaceArchiveRequest verification)
    {
        using var verify = JsonDocument.Parse(DevelopmentArchiveBinding.HostInput(verification));
        return JsonSerializer.Serialize(new { schemaVersion = 1, taskId, verification = verify.RootElement });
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
