using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WhaleDeck.Application.Security;

namespace WhaleDeck.Infrastructure.Security;

public sealed class FileReleaseAuditCatalog(string directory, uint trustedOwner) : IReleaseAuditCatalog
{
    public const string DefaultDirectory = "/run/whaledeck-release-audits";
    private const int ReportLimit = 256 * 1024 * 1024;
    private const int InventoryLimit = 1024 * 1024;
    private const int FindingsLimit = 32 * 1024 * 1024;
    private const int NoFollow = 0x20000;
    private const int NonBlocking = 0x800;
    private const int CloseOnExec = 0x80000;
    private const int DirectoryFlag = 0x10000;
    private const int EmptyPath = 0x1000;
    private const int MetadataMask = 0x20f; // type, mode, nlink, uid and size
    private const int TypeMask = 0xf000;
    private const int DirectoryType = 0x4000;
    private const int RegularFileType = 0x8000;

    public Task<ReleaseAuditList> ListAsync(int take, CancellationToken cancellationToken)
    {
        using var root = OpenRoot();
        if (root is null) return Task.FromResult(new ReleaseAuditList([], 0));
        var fd = root.DangerousGetHandle().ToInt32();
        var names = new DirectoryInfo($"/proc/self/fd/{fd}").EnumerateFiles("*.zip")
            .Select(file => (Name: Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTimeUtc))
            .Where(item => IsHex(item.Name, 64))
            .OrderByDescending(item => item.LastWriteTimeUtc)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .Take(Math.Clamp(take, 1, 50));
        var reports = new List<ReleaseAuditSummary>();
        var unavailable = 0;
        foreach (var (name, _) in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = OpenReport(root, name!);
                if (stream is null) { unavailable++; continue; }
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                reports.Add(ReadInventory(zip, name!, stream.Length).Summary);
            }
            catch (Exception error) when (MalformedReport(error)) { unavailable++; }
        }
        return Task.FromResult(new ReleaseAuditList(reports, unavailable));
    }

    public async Task<ReleaseAuditDetail?> ReadAsync(string reportSha256, CancellationToken cancellationToken)
    {
        await using var stream = await OpenVerifiedAsync(reportSha256, cancellationToken);
        if (stream is null) return null;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var (summary, remediationSha256) = ReadInventory(zip, reportSha256, stream.Length);
            var findings = remediationSha256 is null ? null : ReadFindings(zip, remediationSha256, summary.Images);
            return new ReleaseAuditDetail(summary, findings);
        }
        catch (Exception error) when (MalformedReport(error)) { return null; }
    }

    public async Task<ReleaseAuditDownload?> OpenAsync(string reportSha256, CancellationToken cancellationToken)
    {
        var stream = await OpenVerifiedAsync(reportSha256, cancellationToken);
        if (stream is null) return null;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var summary = ReadInventory(zip, reportSha256, stream.Length).Summary;
            stream.Position = 0;
            return new ReleaseAuditDownload(summary, stream);
        }
        catch (Exception error) when (MalformedReport(error))
        {
            await stream.DisposeAsync();
            return null;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private async Task<FileStream?> OpenVerifiedAsync(string digest, CancellationToken cancellationToken)
    {
        if (!IsHex(digest, 64)) throw new ArgumentException("A lowercase report SHA-256 is required.");
        using var root = OpenRoot();
        var stream = root is null ? null : OpenReport(root, digest);
        if (stream is null) return null;
        try
        {
            var actual = await SHA256.HashDataAsync(stream, cancellationToken);
            if (Convert.ToHexStringLower(actual) == digest)
            {
                stream.Position = 0;
                return stream;
            }
            await stream.DisposeAsync();
            return null;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private SafeFileHandle? OpenRoot()
    {
        if (!OperatingSystem.IsLinux()) return null;
        var handle = Open(Native(directory), DirectoryFlag | NoFollow | CloseOnExec);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error == 2) return null; // host catalog has not been mounted
            throw new IOException("Release audit catalog is unavailable.");
        }
        if (ValidMetadata(handle, DirectoryType, out _)) return handle;
        handle.Dispose();
        throw new IOException("Release audit catalog is unavailable.");
    }

    private FileStream? OpenReport(SafeFileHandle root, string digest)
    {
        var handle = OpenAt(root, Native(digest + ".zip"), NoFollow | NonBlocking | CloseOnExec);
        if (ValidMetadata(handle, RegularFileType, out var info) && info.Links == 1 && info.Size is > 0 and <= ReportLimit)
        {
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }
        handle.Dispose();
        return null;
    }

    private bool ValidMetadata(SafeFileHandle handle, int fileType, out FileMetadata info)
    {
        info = default;
        return !handle.IsInvalid && Statx(handle, [0], EmptyPath, MetadataMask, out info) == 0 &&
            (info.Mask & MetadataMask) == MetadataMask && (info.Mode & TypeMask) == fileType &&
            info.Uid == trustedOwner && (info.Mode & 0x12) == 0; // no group or other write
    }

    private static (ReleaseAuditSummary Summary, string? RemediationSha256) ReadInventory(
        ZipArchive zip, string digest, long length)
    {
        using var document = JsonDocument.Parse(ReadEntry(zip, "inventory.json", InventoryLimit));
        var data = document.RootElement;
        if (data.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException();
        var architecture = data.GetProperty("platform").GetProperty("architecture").GetString();
        if (architecture is not ("amd64" or "arm64")) throw new InvalidDataException();
        var generator = data.GetProperty("generator");
        if (generator.GetProperty("name").GetString() != "syft") throw new InvalidDataException();
        var version = Version(generator);
        var imageRows = data.GetProperty("images");
        if (imageRows.GetArrayLength() is < 1 or > 4096) throw new InvalidDataException();
        var images = new List<ReleaseAuditImage>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in imageRows.EnumerateArray())
        {
            var role = row.GetProperty("target").GetString() ?? "";
            var manifest = row.GetProperty("manifestDigest").GetString() ?? "";
            var packages = row.GetProperty("packages").GetInt64();
            if (role.Length is < 1 or > 160 || !role.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') ||
                !targets.Add(role) || !manifest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !IsHex(manifest[7..], 64) || packages is < 0 or > int.MaxValue)
                throw new InvalidDataException();
            images.Add(new ReleaseAuditImage(role, manifest, packages));
        }
        string? scanVersion = null, remediation = null, exceptionPolicy = null;
        DateTimeOffset? dbBuilt = null;
        if (data.TryGetProperty("scanner", out var scanner))
        {
            if (scanner.GetProperty("name").GetString() != "grype") throw new InvalidDataException();
            scanVersion = Version(scanner);
            dbBuilt = scanner.GetProperty("database").GetProperty("built").GetDateTimeOffset();
            remediation = Hex(scanner, "remediationSha256", 64);
            if (scanner.TryGetProperty("exceptionPolicySha256", out _))
                exceptionPolicy = Hex(scanner, "exceptionPolicySha256", 64);
        }
        return (new ReleaseAuditSummary(digest, Hex(data, "releaseSha256", 64), Hex(data, "sourceRevision", 40),
            Hex(data, "databaseRevision", 40), architecture, version, scanVersion, dbBuilt, length, images, exceptionPolicy), remediation);
    }

    private static ReleaseAuditFindings ReadFindings(ZipArchive zip, string digest, IReadOnlyList<ReleaseAuditImage> images)
    {
        var bytes = ReadEntry(zip, "remediation.json", FindingsLimit);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest) throw new InvalidDataException();
        using var document = JsonDocument.Parse(bytes);
        var data = document.RootElement;
        if (data.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException();
        var subjects = images.ToDictionary(image => image.Target, image => image.ManifestDigest, StringComparer.Ordinal);
        var open = 0;
        var excepted = 0;
        var fixable = 0;
        foreach (var item in data.GetProperty("findings").EnumerateArray())
        {
            if (!subjects.TryGetValue(item.GetProperty("target").GetString() ?? "", out var expected) ||
                item.GetProperty("manifestDigest").GetString() != expected) throw new InvalidDataException();
            switch (item.GetProperty("status").GetString())
            {
                case "open": open++; break;
                case "exception": excepted++; break;
                default: throw new InvalidDataException();
            }
            if (item.GetProperty("fixedIn").GetArrayLength() != 0) fixable++;
        }
        return new ReleaseAuditFindings(data.GetProperty("scannedAt").GetDateTimeOffset(),
            open + excepted, open, excepted, fixable);
    }

    private static byte[] ReadEntry(ZipArchive zip, string name, int limit)
    {
        var entries = zip.Entries.Where(entry => entry.FullName == name).Take(2).ToArray();
        if (entries.Length != 1 || entries[0].Length is <= 0 || entries[0].Length > limit)
            throw new InvalidDataException();
        var bytes = new byte[checked((int)entries[0].Length)];
        using var stream = entries[0].Open();
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static string Version(JsonElement tool)
    {
        var version = tool.GetProperty("version").GetString() ?? "";
        if (version.Length is < 1 or > 32 || !version.All(c => c is >= '0' and <= '9' or '.'))
            throw new InvalidDataException();
        return version;
    }

    private static string Hex(JsonElement item, string property, int length)
    {
        var value = item.GetProperty(property).GetString();
        return IsHex(value, length) ? value! : throw new InvalidDataException();
    }

    private static bool IsHex(string? value, int length) =>
        value?.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool MalformedReport(Exception error) =>
        error is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException;

    private static byte[] Native(string name) => Encoding.UTF8.GetBytes(name + '\0');

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileMetadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(40)] public ulong Size;
    }

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle Open(byte[] path, int flags);

    [DllImport("libc", EntryPoint = "openat", ExactSpelling = true)]
    private static extern SafeFileHandle OpenAt(SafeFileHandle parent, byte[] name, int flags);

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int Statx(SafeFileHandle handle, byte[] name, int flags, uint mask, out FileMetadata result);
}
