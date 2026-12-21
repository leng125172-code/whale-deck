using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ApplicationBackupExportTests
{
    private static ApplicationBackupExportRequest Request() => new()
    {
        Slug = "demo", BackupId = Guid.NewGuid().ToString("N"), RecordId = Guid.NewGuid().ToString("N"),
        ArchiveBytes = 36000, Checksum = new string('a', 64), ActorSubject = "admin", TraceId = "fixture"
    };

    [Fact]
    public void AuthorizationBindsEveryRequestFieldAndIsConsumedOnce()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var file = Path.Combine(directory.FullName, "key");
            File.WriteAllBytes(file, key);
            using var config = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = file }).Build() as ConfigurationRoot;
            var validator = new CapabilityValidator(config!);
            var request = Request();
            var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N");
            var payload = ApplicationBackupExportBinding.Payload(expires, nonce, ApplicationBackupExportBinding.Method,
                ApplicationBackupExportBinding.Hash(request));
            var signature = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload)));
            var token = $"{expires}.{nonce}.{signature}";
            Assert.False(validator.Validate(token, ApplicationBackupExportBinding.Method));
            Action<ApplicationBackupExportRequest>[] changes =
            [
                r => r.Slug = "other", r => r.RecordId = Guid.NewGuid().ToString("N"), r => r.ArchiveBytes++,
                r => r.BackupId = Guid.NewGuid().ToString("N"), r => r.Checksum = new string('b', 64),
                r => r.TraceId = "changed", r => r.ActorSubject = "different"
            ];
            foreach (var change in changes)
            {
                var changed = request.Clone();
                change(changed);
                Assert.False(validator.ValidateBackupExport(token, changed));
            }
            Assert.True(validator.ValidateBackupExport(token, request));
            Assert.False(validator.ValidateBackupExport(token, request));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task TransferUsesBoundedOrderedFramesAndSeparateTransportDigest()
    {
        var request = Request();
        var output = new Writer();
        var bytes = RandomNumberGenerator.GetBytes(40960 + 8);
        BinaryPrimitives.WriteInt64BigEndian(bytes, 40960);
        using var source = new MemoryStream(bytes);
        var end = await ApplicationBackupExportGrpcService.SendAsync(request, source, output, default);
        Assert.Equal("end", end.Kind);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(8))), end.Sha256);
        Assert.Equal(request.Checksum, end.Version);
        Assert.Collection(output.Frames,
            metadata => Assert.Equal(request.BackupId + ".tar", metadata.Metadata.Name),
            first => Assert.Equal(32768, first.Data.Length),
            second => Assert.Equal(32768, second.Offset));
    }

    [Theory]
    [InlineData(40959)]
    [InlineData(40961)]
    [InlineData(0)]
    public async Task TruncatedOrExtendedTransferNeverEmitsEnd(int length)
    {
        var data = new byte[length + 8];
        BinaryPrimitives.WriteInt64BigEndian(data, 40960);
        using var stream = new MemoryStream(data);
        var output = new Writer();
        if (length > 40960)
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplicationBackupExportGrpcService.SendAsync(Request(), stream, output, default));
        else
            await Assert.ThrowsAsync<EndOfStreamException>(() => ApplicationBackupExportGrpcService.SendAsync(Request(), stream, output, default));
        Assert.DoesNotContain(output.Frames, frame => frame.Kind == "end");
    }

    private sealed class Writer : IServerStreamWriter<FileDownloadFrame>
    {
        public List<FileDownloadFrame> Frames { get; } = [];
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(FileDownloadFrame message, CancellationToken cancellationToken) => WriteAsync(message);
        public Task WriteAsync(FileDownloadFrame message) { Frames.Add(message); return Task.CompletedTask; }
    }
}
