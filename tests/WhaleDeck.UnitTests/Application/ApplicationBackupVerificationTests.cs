using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.UnitTests.Application;

public sealed class ApplicationBackupVerificationTests
{
    private static readonly Guid Job = Guid.Parse("47843530-6703-43bd-9874-21dd8b13a734");
    private static BackupRecord Original() => new()
    {
        JobId = Job, Status = "Succeeded", RelativePath = $"demo/{Job:N}.tar.gz",
        ChecksumAlgorithm = "SHA256", Checksum = new string('a', 64), SizeBytes = 192
    };

    private static Dictionary<string, object?> Receipt() => new()
    {
        ["backupId"] = Job.ToString("N"), ["slug"] = "demo", ["relativePath"] = Original().RelativePath,
        ["verified"] = true, ["checksumAlgorithm"] = "SHA256", ["checksum"] = Original().Checksum,
        ["sizeBytes"] = 192, ["namedVolumes"] = Array.Empty<string>()
    };

    [Fact]
    public void MatchingReceiptCanRecheckAPreviouslyFailedVerification()
    {
        var record = Original();
        record.ErrorCode = "APPLICATION_BACKUP_VERIFICATION_FAILED";
        Assert.True(ApplicationBackupVerification.Matches(record, "application:demo", JsonSerializer.Serialize(Receipt())));
    }

    [Theory]
    [InlineData("checksum", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    [InlineData("checksumAlgorithm", "MD5")]
    [InlineData("verified", false)]
    [InlineData("verified", "true")]
    [InlineData("sizeBytes", 193)]
    [InlineData("sizeBytes", "192")]
    [InlineData("slug", "other")]
    [InlineData("relativePath", "demo/other.tar.gz")]
    [InlineData("backupId", "47843530670343bd987421dd8b13a735")]
    public void RejectsChangedOrMissingFields(string field, object changed)
    {
        var receipt = Receipt();
        receipt[field] = changed;
        Assert.False(ApplicationBackupVerification.Matches(Original(), "application:demo", JsonSerializer.Serialize(receipt)));
        receipt.Remove(field);
        Assert.False(ApplicationBackupVerification.Matches(Original(), "application:demo", JsonSerializer.Serialize(receipt)));
    }

    [Fact]
    public void RejectsExpiredWrongScopeAndAmbiguousResults()
    {
        var json = JsonSerializer.Serialize(Receipt());
        var expired = Original();
        expired.Status = "Expired";
        Assert.False(ApplicationBackupVerification.Matches(expired, "application:demo", json));
        Assert.False(ApplicationBackupVerification.Matches(Original(), "application:other", json));
        foreach (var invalid in new[] { "", "[", "null", "{}", "[]", "{\"verified\":false," + json[1..] })
            Assert.False(ApplicationBackupVerification.Matches(Original(), "application:demo", invalid));
    }
}
