using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ReleaseAuditScanRpcTests
{
    private static ReleaseAuditScanRequest Request() =>
        new() { JobId = Guid.NewGuid().ToString("N"), ReleaseSha256 = new string('a', 64) };

    [Fact]
    public void StartSignatureBindsTheMethodDigestAndJobAndCannotBeReplayed()
    {
        var keyFile = Path.GetTempFileName();
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(keyFile, key);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = keyFile }).Build();
            var validator = new CapabilityValidator(configuration);
            var request = Request();
            var expires = DateTimeOffset.UtcNow.AddSeconds(40).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N");
            var signature = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(
                ReleaseAuditScanBinding.Payload(expires, nonce, ReleaseAuditScanBinding.Start, ReleaseAuditScanBinding.Hash(request)))));
            var token = $"{expires}.{nonce}.{signature}";

            Assert.False(validator.Validate(token, ReleaseAuditScanBinding.Start));
            Assert.False(validator.ValidateReleaseAuditScan(token, ReleaseAuditScanBinding.Cancel, request));
            var changed = request.Clone();
            changed.ReleaseSha256 = new string('b', 64);
            Assert.False(validator.ValidateReleaseAuditScan(token, ReleaseAuditScanBinding.Start, changed));
            changed = request.Clone();
            changed.JobId = Guid.NewGuid().ToString("N");
            Assert.False(validator.ValidateReleaseAuditScan(token, ReleaseAuditScanBinding.Start, changed));
            Assert.True(validator.ValidateReleaseAuditScan(token, ReleaseAuditScanBinding.Start, request));
            Assert.False(validator.ValidateReleaseAuditScan(token, ReleaseAuditScanBinding.Start, request));
        }
        finally { File.Delete(keyFile); }
    }

    [Fact]
    public void OnlyExactTerminalReceiptMayPublishAReportDigest()
    {
        var request = Request();
        var report = new string('b', 64);
        var input = new JsonObject
        {
            ["jobId"] = request.JobId, ["releaseSha256"] = request.ReleaseSha256,
            ["state"] = "Succeeded", ["code"] = "RELEASE_SCAN_COMPLETED", ["reportSha256"] = report
        };
        Assert.Equal(report, ReleaseAuditScanGrpcService.Parse(request, input.ToJsonString()).ReportSha256);

        void Reject(string property, JsonNode? value)
        {
            var changed = input.DeepClone().AsObject();
            changed[property] = value;
            var error = Assert.Throws<RpcException>(() => ReleaseAuditScanGrpcService.Parse(request, changed.ToJsonString()));
            Assert.Equal(StatusCode.DataLoss, error.StatusCode);
        }
        Reject("jobId", Guid.NewGuid().ToString("N"));
        Reject("releaseSha256", new string('c', 64));
        Reject("reportSha256", null);
        Reject("reportSha256", "/tmp/other.zip");
        Reject("state", "Canceled");
        Reject("code", "RELEASE_SCAN_EXECUTION_FAILED");
        Reject("path", "/tmp/other.zip");
        var duplicate = input.ToJsonString().Insert(1, "\"state\":\"Running\",");
        Assert.Equal(StatusCode.DataLoss,
            Assert.Throws<RpcException>(() => ReleaseAuditScanGrpcService.Parse(request, duplicate)).StatusCode);
    }

    [Theory]
    [InlineData("RELEASE_SCAN_DATABASE_INVALID")]
    [InlineData("RELEASE_SCAN_DATABASE_STALE")]
    [InlineData("RELEASE_SCAN_EXCEPTION_INVALID")]
    public void ScanInputFailureRetainsItsSpecificCodeWithoutAReport(string code)
    {
        var request = Request();
        var input = new JsonObject
        {
            ["jobId"] = request.JobId, ["releaseSha256"] = request.ReleaseSha256,
            ["state"] = "Failed", ["code"] = code
        };
        var receipt = ReleaseAuditScanGrpcService.Parse(request, input.ToJsonString());
        Assert.Equal(code, receipt.Code);
        Assert.Equal("", receipt.ReportSha256);
    }
}
