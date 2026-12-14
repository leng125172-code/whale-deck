using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.Agent.Sites;

/// <summary>
/// A registered external website root, opened without aliases and pinned by a retained descriptor.
/// Metadata paths and their trusted owner come from installed server configuration, never a request.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class RegisteredSiteContent : IDisposable
{
    public const string RootId = "whaledeck.files.sites";
    // O_PATH retains identity and supports openat/statx without requiring ancestor
    // directory listing permission. Actual content read/search access is checked separately.
    private const int DirectoryFlags = 2097152 | 65536 | 131072 | 524288;
    private static readonly string[] ProtectedRoots = ["/etc", "/proc", "/sys", "/dev", "/run", "/usr", "/bin", "/sbin", "/lib", "/lib64", "/boot",
        "/var/lib/docker", "/var/lib/containerd", "/var/lib/whaledeck-agent", "/var/lib/whaledeck-files"];
    private static readonly HashSet<string> RootFields = ["id", "type", "externalId", "protectionLevel", "path", "ownerUid", "ownerGid", "allowedActions"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _rootsFile;
    private readonly string _managedFile;
    private readonly uint _metadataOwner;
    private readonly Policy _policy;
    private readonly SafeFileHandle _directory;
    private readonly Identity _identity;
    public string Path => _policy.Path;
    public string Fingerprint { get; }

    private RegisteredSiteContent(string rootsFile, string managedFile, uint metadataOwner, Policy policy, SafeFileHandle directory)
    {
        _rootsFile = rootsFile; _managedFile = managedFile; _metadataOwner = metadataOwner;
        _policy = policy; _directory = directory; _identity = DirectoryIdentity(Stat(directory), policy);
        Fingerprint = Hash(JsonSerializer.Serialize(new { rootId = RootId, policy, identity = _identity }, Json));
    }

    public static RegisteredSiteContent Open(string rootsFile, string managedFile, uint trustedMetadataOwner = 0)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var policy = ReadPolicy(rootsFile, managedFile, trustedMetadataOwner);
        var directory = OpenDirectory(policy.Path, trustedMetadataOwner, policy.OwnerUid, policy.OwnerGid);
        try { return new(rootsFile, managedFile, trustedMetadataOwner, policy, directory); }
        catch { directory.Dispose(); throw; }
    }

    public void RequireCurrent()
    {
        if (_directory.IsClosed || ReadPolicy(_rootsFile, _managedFile, _metadataOwner) != _policy) throw Changed();
        using var current = OpenDirectory(Path, _metadataOwner, _policy.OwnerUid, _policy.OwnerGid);
        if (DirectoryIdentity(Stat(current), _policy) != _identity || DirectoryIdentity(Stat(_directory), _policy) != _identity) throw Changed();
    }

    public void RequireReadable(string runtimeUser)
    {
        RequireCurrent();
        var ids = runtimeUser.Split(':');
        if (ids.Length != 2 || !uint.TryParse(ids[0], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid == 0 ||
            !uint.TryParse(ids[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gid) || gid == 0) throw Invalid();
        // The kernel evaluates ACLs and actual effective identity. Container supplementary groups
        // can differ; its effective access is checked separately after mounting.
        if (uid != SitePublicationFiles.EffectiveUserId || AccessAt(_directory, [0], 5, 4096 | 512) != 0) throw new InvalidOperationException("SITE_CONTENT_RUNTIME_UNREADABLE");
    }

    public void RequireSeparateFrom(ResourceRegistry registry, string runtimeRoot)
    {
        RequireCurrent();
        if (Overlap(Path, Canonical(runtimeRoot)) || registry.All.Any(resource => resource.Path is not null &&
            resource.ProtectionLevel is "ControlPlane" or "CriticalData" or "IdentityCore" && Overlap(Path, Canonical(resource.Path))))
            throw new InvalidOperationException("SITE_CONTENT_PROTECTED_OVERLAP");
    }

    /// <summary>Compare the fixed container stat output with the actual opened host directory, not its pathname.</summary>
    public void RequireMountedIdentity(string output)
    {
        RequireCurrent();
        var expected = string.Join(':', _identity.Device.ToString(CultureInfo.InvariantCulture), _identity.Inode.ToString(CultureInfo.InvariantCulture),
            _identity.Uid.ToString(CultureInfo.InvariantCulture), _identity.Gid.ToString(CultureInfo.InvariantCulture), Convert.ToString(_identity.Mode & 4095, 8));
        if (output != expected + "\n") throw new InvalidOperationException("SITE_CONTENT_MOUNT_IDENTITY_CHANGED");
    }
    public void Dispose() => _directory.Dispose();

    private static Policy ReadPolicy(string rootsFile, string managedFile, uint owner)
    {
        try
        {
            using var managed = ReadOwned(managedFile, owner);
            var profile = managed.RootElement;
            if (profile.ValueKind != JsonValueKind.Object || profile.EnumerateObject().Count() != 2 ||
                profile.GetProperty("schemaVersion").GetInt32() != 1) throw Invalid();
            var dataRoot = Canonical(profile.GetProperty("dataRoot").GetString());
            using var roots = ReadOwned(rootsFile, owner);
            if (roots.RootElement.ValueKind != JsonValueKind.Array || roots.RootElement.GetArrayLength() is < 1 or > 128) throw Invalid();
            var entries = roots.RootElement.EnumerateArray().ToArray();
            var names = entries.Select(entry => entry.GetProperty("id").GetString()).ToArray();
            if (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length) throw Invalid();
            var entry = entries.Single(value => value.GetProperty("id").GetString() == RootId);
            if (entry.EnumerateObject().Count() != RootFields.Count || entry.EnumerateObject().Any(property => !RootFields.Contains(property.Name))) throw Invalid();
            var path = Canonical(entry.GetProperty("path").GetString());
            if (entry.GetProperty("type").GetString() != "FileRoot" || entry.GetProperty("protectionLevel").GetString() != "Managed" ||
                path != dataRoot + "/sites" || !entry.GetProperty("ownerUid").TryGetUInt32(out var uid) || !entry.GetProperty("ownerGid").TryGetUInt32(out var gid)) throw Invalid();
            var actions = entry.GetProperty("allowedActions").EnumerateArray().Select(value => value.GetString()).ToArray();
            if (actions.Length is < 1 or > 64 || actions.Any(action => action is null || action.Length is < 1 or > 96 ||
                action.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-')) || actions.Distinct(StringComparer.Ordinal).Count() != actions.Length ||
                !actions.Contains("files-stat", StringComparer.Ordinal) || !actions.Contains("files-download", StringComparer.Ordinal) ||
                !actions.Contains("files-upload", StringComparer.Ordinal)) throw Invalid();
            foreach (var peer in entries.Where(value => value.GetProperty("id").GetString() != RootId))
                if (Overlap(path, Canonical(peer.GetProperty("path").GetString()))) throw Invalid();
            foreach (var protectedRoot in ProtectedRoots)
                if (Overlap(path, protectedRoot)) throw Invalid();
            return new(path, uid, gid, string.Join('\n', actions.Order(StringComparer.Ordinal)));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Invalid(); }
    }

    internal static JsonDocument ReadOwned(string path, uint owner)
    {
        path = Canonical(path);
        using var parent = OpenDirectory(System.IO.Path.GetDirectoryName(path)!, owner, owner);
        using var handle = OpenAt(parent, System.IO.Path.GetFileName(path), 131072 | 524288 | 2048);
        var before = Stat(handle);
        if ((before.Mode & 61440) != 32768 || before.Uid != owner || before.Links != 1 || before.Size is 0 or > 65536 ||
            (before.Mode & 4095) is not (384 or 416 or 420)) throw Invalid();
        using var stream = new FileStream(handle, FileAccess.Read);
        var bytes = new byte[(int)before.Size]; stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Invalid();
        var after = Stat(handle);
        if (before.Inode != after.Inode || before.Size != after.Size || before.Uid != after.Uid || before.Gid != after.Gid ||
            before.Mode != after.Mode || before.Links != after.Links || before.ModifiedSeconds != after.ModifiedSeconds ||
            before.ModifiedNanoseconds != after.ModifiedNanoseconds || before.ChangedSeconds != after.ChangedSeconds || before.ChangedNanoseconds != after.ChangedNanoseconds) throw Invalid();
        var content = bytes.AsMemory();
        if (content.Span.StartsWith("\uFEFF"u8)) content = content[3..];
        var document = JsonDocument.Parse(content, new() { MaxDepth = 16 });
        try { Unique(document.RootElement); return document; }
        catch { document.Dispose(); throw; }
    }

    private static void Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject()) { if (!names.Add(property.Name)) throw Invalid(); Unique(property.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var element in value.EnumerateArray()) Unique(element);
    }
    private static SafeFileHandle OpenDirectory(string path, uint metadataOwner, uint contentOwner, uint? writableGroup = null)
    {
        path = Canonical(path);
        var current = new SafeFileHandle((nint)OpenNative([47, 0], DirectoryFlags), ownsHandle: true);
        try
        {
            RequireDirectory(Stat(current), metadataOwner, contentOwner, writableGroup);
            foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var child = OpenAt(current, component, DirectoryFlags);
                try { RequireDirectory(Stat(child), metadataOwner, contentOwner, writableGroup); }
                catch { child.Dispose(); throw; }
                current.Dispose(); current = child;
            }
            return current;
        }
        catch { current.Dispose(); throw; }
    }
    private static void RequireDirectory(StatValue value, uint metadataOwner, uint contentOwner, uint? writableGroup)
    {
        if ((value.Mode & 61440) != 16384 || (value.Mode & 2) != 0 ||
            (value.Mode & 16) != 0 && (writableGroup is null || value.Gid != writableGroup) ||
            value.Uid != 0 && value.Uid != metadataOwner && value.Uid != contentOwner) throw Invalid();
    }
    private static Identity DirectoryIdentity(StatValue value, Policy policy)
    {
        if ((value.Mode & 61440) != 16384 || value.Uid != policy.OwnerUid || value.Gid != policy.OwnerGid ||
            value.Inode == 0 || (value.Mask & 2048) == 0 || (value.Mode & 2) != 0 || (value.Mode & 2048) != 0) throw Invalid();
        var device = ((ulong)(value.DeviceMajor & 4095) << 8) | (value.DeviceMinor & 255) |
            ((ulong)(value.DeviceMinor & ~255u) << 12) | ((ulong)(value.DeviceMajor & ~4095u) << 32);
        return new(device, value.Inode, value.Uid, value.Gid, value.Mode, value.BirthSeconds, value.BirthNanoseconds);
    }
    private static SafeFileHandle OpenAt(SafeFileHandle parent, string name, int flags)
    {
        var descriptor = OpenAtNative(parent, Encoding.UTF8.GetBytes(name + "\0"), flags);
        if (descriptor < 0) throw Invalid();
        return new((nint)descriptor, ownsHandle: true);
    }
    private static StatValue Stat(SafeFileHandle handle)
    {
        if (handle.IsInvalid || handle.IsClosed || Statx(handle, [0], 4096 | 256, 4095, out var value) != 0) throw Invalid();
        return value;
    }
    private static string Canonical(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "/" || !System.IO.Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
            Encoding.UTF8.GetByteCount(path) > 2048 || System.IO.Path.GetFullPath(path) != path || path.EndsWith('/')) throw Invalid();
        return path;
    }
    private static bool Overlap(string left, string right) => left == right || left.StartsWith(right + "/", StringComparison.Ordinal) || right.StartsWith(left + "/", StringComparison.Ordinal);
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static InvalidOperationException Invalid() => new("SITE_CONTENT_REGISTRATION_UNSAFE");
    private static InvalidOperationException Changed() => new("SITE_CONTENT_REGISTRATION_CHANGED");
    private sealed record Policy(string Path, uint OwnerUid, uint OwnerGid, string Actions);
    private sealed record Identity(ulong Device, ulong Inode, uint Uid, uint Gid, ushort Mode, long BirthSeconds, uint BirthNanoseconds);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatValue
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Uid;
        [FieldOffset(24)] internal uint Gid;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal ulong Size;
        [FieldOffset(80)] internal long BirthSeconds;
        [FieldOffset(88)] internal uint BirthNanoseconds;
        [FieldOffset(96)] internal long ChangedSeconds;
        [FieldOffset(104)] internal uint ChangedNanoseconds;
        [FieldOffset(112)] internal long ModifiedSeconds;
        [FieldOffset(120)] internal uint ModifiedNanoseconds;
        [FieldOffset(136)] internal uint DeviceMajor;
        [FieldOffset(140)] internal uint DeviceMinor;
    }
    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int OpenNative([In] byte[] path, int flags);
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)] private static extern int OpenAtNative(SafeFileHandle parent, [In] byte[] path, int flags);
    [DllImport("libc", EntryPoint = "faccessat", SetLastError = true)] private static extern int AccessAt(SafeFileHandle descriptor, [In] byte[] path, int mode, int flags);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)] private static extern int Statx(SafeFileHandle descriptor, [In] byte[] path, int flags, uint mask, out StatValue value);
}
