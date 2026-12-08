using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Security;

public static class ReleaseAuditScan
{
    public const string Area = "release-audit";
    public const string Action = "scan";
    public const string JobType = Area + "." + Action;

    public static string RequireDigest(string? value) =>
        value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? value : throw new ArgumentException("A lowercase SHA-256 release digest is required.");

    public static string ReadDigest(string requestJson)
    {
        using var request = JsonDocument.Parse(requestJson);
        return RequireDigest(request.RootElement.GetProperty("resourceId").GetString());
    }
}

public interface IReleaseAuditScanGateway
{
    Task<AgentOperationDto> StartAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken);
    Task<AgentOperationDto> ObserveAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken);
    Task<AgentOperationDto> CancelAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken);
}
