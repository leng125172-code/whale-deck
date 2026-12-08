using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Security;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IReleaseAuditScanGateway
{
    public Task<AgentOperationDto> StartAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken) =>
        ScanAsync(ReleaseAuditScanBinding.Start, jobId, releaseSha256, cancellationToken);

    public Task<AgentOperationDto> ObserveAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken) =>
        ScanAsync(ReleaseAuditScanBinding.Observe, jobId, releaseSha256, cancellationToken);

    public Task<AgentOperationDto> CancelAsync(Guid jobId, string releaseSha256, CancellationToken cancellationToken) =>
        ScanAsync(ReleaseAuditScanBinding.Cancel, jobId, releaseSha256, cancellationToken);

    private async Task<AgentOperationDto> ScanAsync(
        string method, Guid jobId, string digest, CancellationToken cancellationToken)
    {
        var request = new ReleaseAuditScanRequest { JobId = jobId.ToString("N"), ReleaseSha256 = digest };
        if (!ReleaseAuditScanBinding.IsValid(request)) throw new ArgumentException("Invalid release scan binding.");
        if (_capabilityKey is not { Length: >= 32 })
            throw new RpcException(new Status(StatusCode.Unavailable, "RELEASE_SCAN_CAPABILITY_UNAVAILABLE"));

        var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var signature = HMACSHA256.HashData(_capabilityKey, Encoding.UTF8.GetBytes(
            ReleaseAuditScanBinding.Payload(expires, nonce, method, ReleaseAuditScanBinding.Hash(request))));
        var headers = new Metadata { { "x-whaledeck-capability", $"{expires}.{nonce}.{Convert.ToHexString(signature)}" } };
        var client = new ReleaseAuditScanService.ReleaseAuditScanServiceClient(_channel);
        var deadline = DateTime.UtcNow.AddSeconds(25);
        var receipt = method switch
        {
            ReleaseAuditScanBinding.Start => await client.StartAsync(request, headers, deadline, cancellationToken),
            ReleaseAuditScanBinding.Observe => await client.ObserveAsync(request, headers, deadline, cancellationToken),
            ReleaseAuditScanBinding.Cancel => await client.CancelAsync(request, headers, deadline, cancellationToken),
            _ => throw new InvalidOperationException()
        };
        if (!ReleaseAuditScanBinding.Matches(request, receipt))
            throw new RpcException(new Status(StatusCode.DataLoss, "RELEASE_SCAN_RECEIPT_INVALID"));
        var phase = receipt.State switch
        {
            "Running" => "ScanningRelease",
            "Canceling" => "CancellationRequested",
            "Failed" => "ScanFailed",
            "Succeeded" => "Completed",
            _ => "Canceled"
        };
        return new(jobId.ToString("D"), receipt.State == "Canceling" ? "Running" : receipt.State, phase,
            receipt.State == "Succeeded" ? 100 : 0, receipt.State == "Failed" ? receipt.Code : null,
            receipt.State == "Succeeded" ? JsonSerializer.Serialize(new
                { releaseSha256 = digest, reportSha256 = receipt.ReportSha256 }) : null);
    }
}
