using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IApplicationBackupExportGateway
{
    public async IAsyncEnumerable<FileDownloadPart> ExportAsync(TerminalActor actor, ApplicationBackupExport backup,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new ApplicationBackupExportRequest
        {
            ActorSubject = actor.Subject, TraceId = actor.TraceId, RecordId = backup.Id.ToString("N"),
            BackupId = backup.JobId.ToString("N"), Slug = backup.Slug, Checksum = backup.Checksum, ArchiveBytes = backup.ArchiveBytes
        };
        if (_capabilityKey is not { Length: >= 32 } || !ApplicationBackupExportBinding.IsValid(request))
            throw new FileTransferRejectedException();
        var capabilities = await GetCapabilitiesAsync(cancellationToken);
        if (capabilities.ProtocolMajor != 1 || !capabilities.Capabilities.Contains(ApplicationBackupExportBinding.Capability))
            throw new FileTransferRejectedException();
        var expires = DateTimeOffset.UtcNow.AddSeconds(45).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var payload = ApplicationBackupExportBinding.Payload(expires, nonce, ApplicationBackupExportBinding.Method,
            ApplicationBackupExportBinding.Hash(request));
        var signature = HMACSHA256.HashData(_capabilityKey, Encoding.UTF8.GetBytes(payload));
        var headers = new Metadata { { "x-whaledeck-capability", $"{expires}.{nonce}.{Convert.ToHexString(signature)}" } };
        var client = new ApplicationBackupExportService.ApplicationBackupExportServiceClient(_channel);
        using var call = client.Download(request, headers, DateTime.UtcNow.AddMinutes(30), cancellationToken);
        while (await call.ResponseStream.MoveNext(cancellationToken))
        {
            var frame = call.ResponseStream.Current;
            var entry = frame.Metadata;
            yield return new(frame.Kind, entry is null ? null : new FileEntryDto(entry.Name, entry.Kind, entry.SizeBytes,
                entry.ModifiedAtUnixMs, entry.Version, entry.Mode, entry.IsProtected), frame.Data.Memory, frame.Offset,
                frame.Sha256, frame.Version, frame.SizeBytes);
        }
    }
}
