using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Grpc.Core;
using Microsoft.Win32.SafeHandles;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

// Fixed local roots only. No caller-supplied paths or privileged helper.
internal sealed class HostDirectoryUsage(int limit, TimeSpan budget, CancellationToken cancellation)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const int DirectoryFlags = 0x10000 | 0x20000 | 0x80000; // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC
    private const uint Fields = 0x1501; // STATX_TYPE | INO | BLOCKS | MNT_ID
    private readonly HashSet<ulong> seen = [];
    private readonly Dictionary<string, ulong> groups = new(StringComparer.Ordinal);
    private readonly Stopwatch elapsed = new();
    private int entries;
    private int skipped;
    private bool stopped;
    private ulong mount;

    internal static async Task<ResourceCollectionResponse> ScanAsync(CancellationToken cancellation)
    {
        if (!OperatingSystem.IsLinux()) throw new RpcException(new Status(StatusCode.Unimplemented, "Linux required"));
        if (!await Gate.WaitAsync(0, cancellation))
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Storage scan already running"));
        try
        {
            var response = new ResourceCollectionResponse();
            foreach (var path in new[] { "/var/log", "/var/cache" })
                response.Resources.Add(new HostDirectoryUsage(20000, TimeSpan.FromSeconds(2), cancellation).Scan(path));
            return response;
        }
        finally { Gate.Release(); }
    }

    internal IEnumerable<ResourceSnapshot> Scan(string path)
    {
        cancellation.ThrowIfCancellationRequested();
        elapsed.Start();
        using var parent = OpenDirectory(-100, Path.GetDirectoryName(path)!);
        using var root = parent.IsInvalid ? new SafeFileHandle(new IntPtr(-1), true)
            : OpenDirectory(parent.DangerousGetHandle().ToInt32(), Path.GetFileName(path));
        Stat info = default;
        var readable = !root.IsInvalid && Local(root) && TryStat(root, "", out info);
        if (readable)
        {
            mount = info.Mount;
            Visit(root, path, 0);
        }
        var state = !readable ? "Unavailable" : stopped ? "Limited" : skipped > 0 ? "Partial" : "Complete";
        var summary = Row(path, state, "StorageRoot");
        summary.Attributes["entries"] = entries.ToString(CultureInfo.InvariantCulture);
        summary.Attributes["skipped"] = skipped.ToString(CultureInfo.InvariantCulture);
        if (readable) summary.Attributes["allocatedBytes"] = groups.Values.Aggregate(0UL, (a, b) => a + b).ToString(CultureInfo.InvariantCulture);
        yield return summary;
        foreach (var (name, size) in groups.Where(pair => pair.Key != path).OrderByDescending(pair => pair.Value).Take(8))
        {
            var row = Row(name, state, "StorageDirectory");
            row.Attributes["root"] = path;
            row.Attributes["allocatedBytes"] = size.ToString(CultureInfo.InvariantCulture);
            yield return row;
        }
    }

    private static ResourceSnapshot Row(string path, string state, string type) => new()
    {
        ResourceId = "storage-usage:" + path, DisplayName = path, ResourceType = type, State = state, ProtectedResource = true
    };

    private void Visit(SafeFileHandle directory, string group, int depth)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries($"/proc/self/fd/{directory.DangerousGetHandle()}"))
            {
                cancellation.ThrowIfCancellationRequested();
                if (entries >= limit || elapsed.Elapsed >= budget) { stopped = true; return; }
                entries++;
                var name = Path.GetFileName(entry);
                if (name.Contains('\uFFFD') || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) || !TryStat(directory, name, out var item) || item.Mount != mount)
                {
                    skipped++;
                    continue;
                }
                var kind = item.Mode & 0xf000;
                if (kind is not (0x4000 or 0x8000)) { skipped++; continue; }
                if (!seen.Add(item.Inode)) continue;
                var key = depth == 0 && kind == 0x4000 ? Path.Join(group, name) : group;
                groups[key] = groups.GetValueOrDefault(key) + item.Blocks * 512;
                if (kind != 0x4000) continue;
                if (depth >= 24) { skipped++; continue; }
                using var child = OpenDirectory(directory.DangerousGetHandle().ToInt32(), name);
                if (child.IsInvalid || !TryStat(child, "", out var opened) || opened.Mount != mount || opened.Inode != item.Inode)
                {
                    skipped++;
                    continue;
                }
                Visit(child, key, depth + 1);
                if (stopped) return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
        finally { GC.KeepAlive(directory); }
    }

    private static SafeFileHandle OpenDirectory(int parent, string name) =>
        new(new IntPtr(OpenAt(parent, Encoding.UTF8.GetBytes(name + "\0"), DirectoryFlags)), ownsHandle: true);

    private static bool TryStat(SafeFileHandle parent, string name, out Stat info) =>
        Statx(parent, Encoding.UTF8.GetBytes(name + "\0"), 0x1900, Fields, out info) == 0 && (info.Mask & Fields) == Fields; // EMPTY_PATH, NO_AUTOMOUNT, NOFOLLOW

    // ext, XFS, Btrfs, tmpfs and overlay. Skip network and unknown filesystems.
    private static bool Local(SafeFileHandle root) => StatFs(root, out var fs) == 0 &&
        fs.Type is 0xef53 or 0x58465342 or 0x9123683e or 0x01021994 or 0x794c7630;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileSystem { [FieldOffset(0)] internal long Type; }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(48)] internal ulong Blocks;
        [FieldOffset(144)] internal ulong Mount;
    }

    [DllImport("libc", EntryPoint = "openat")] private static extern int OpenAt(int parent, [In] byte[] name, int flags);
    [DllImport("libc", EntryPoint = "statx")] private static extern int Statx(SafeFileHandle parent, [In] byte[] name, int flags, uint fields, out Stat stat);
    [DllImport("libc", EntryPoint = "fstatfs")] private static extern int StatFs(SafeFileHandle parent, out FileSystem fs);
}
