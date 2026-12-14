using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Agent.Sites;

/// <summary>Linux-only, private Agent state. Never accepts a request-supplied path.</summary>
[SupportedOSPlatform("linux")]
internal sealed partial class SitePublicationFiles
{
    internal static readonly SemaphoreSlim ProcessGate = new(1, 1);
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly string _root;
    internal string Root => _root;
    internal static uint EffectiveUserId => GetUid();

    internal SitePublicationFiles(string registeredRoot, bool existingOnly = false)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        _root = Path.GetFullPath(registeredRoot);
        if (_root != registeredRoot || _root == "/") throw Invalid();
        CheckDirectoryChain(_root);
        var root = Stat(_root);
        if (root.Uid != GetUid() || (root.Mode & 511) != 448) throw Invalid();
        foreach (var name in new[] { "generations", "receipts" })
        {
            if (existingOnly)
            {
                var path = Resolve(name);
                CheckDirectoryChain(path);
                var entry = Stat(path);
                if (entry.Uid != GetUid() || (entry.Mode & 511) != 448) throw Invalid();
            }
            else EnsureDirectory(name);
        }
    }

    internal FileStream Lock(bool existingOnly = false, bool allowResumeIntent = false)
    {
        var path = Resolve("publication.lock");
        if (!File.Exists(path))
        {
            if (existingOnly) throw Invalid();
            using var created = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough) { };
            File.SetUnixFileMode(path, PrivateFile);
        }
        CheckFile(path, 0);
        var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        try { file.Lock(0, 1); }
        catch { file.Dispose(); throw new InvalidOperationException("SITE_PUBLICATION_BUSY"); }
        try
        {
            if (!allowResumeIntent && Exists("resume-intent.json"))
                throw new InvalidOperationException("SITE_RUNTIME_RESUME_UNRESOLVED");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal bool Exists(string relative)
    {
        var path = Resolve(relative);
        if (Directory.Exists(path)) throw Invalid();
        return File.Exists(path);
    }

    internal void PrepareResumeReceipts()
    {
        EnsureDirectory("resume-receipts");
        if (Directory.EnumerateFileSystemEntries(Resolve("resume-receipts")).Take(1024).Count() >= 1024)
            throw new InvalidOperationException("SITE_RUNTIME_RESUME_RETENTION_REQUIRED");
    }

    internal void SyncResumeReceipts() => SyncDirectory(Resolve("resume-receipts"));

    internal void EnsureContentDirectory() => EnsureDirectory("content");

    internal void RequireDispatchCapacity()
    {
        EnsureDirectory("dispatches");
        if (Directory.EnumerateFiles(Resolve("dispatches")).Take(4096).Count() >= 4096)
            throw new InvalidOperationException("SITE_PUBLICATION_RETENTION_REQUIRED");
    }

    internal string Read(string relative, int maximumBytes = 65536) => new UTF8Encoding(false, true).GetString(ReadBytes(relative, maximumBytes));

    internal byte[] ReadBytes(string relative, int maximumBytes)
    {
        var path = Resolve(relative);
        CheckFile(path, maximumBytes);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > maximumBytes) throw Invalid();
        var bytes = new byte[checked((int)stream.Length)];
        try { stream.ReadExactly(bytes); return bytes; }
        catch { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    internal T ReadJson<T>(string relative) => JsonSerializer.Deserialize<T>(Read(relative, 256 * 1024)) ?? throw Invalid();
    internal void WriteJson<T>(string relative, T value) => Write(relative, JsonSerializer.Serialize(value));

    internal void Write(string relative, string text) => WriteBytes(relative, Encoding.UTF8.GetBytes(text));

    internal void WriteBytes(string relative, ReadOnlySpan<byte> bytes)
    {
        var target = Resolve(relative);
        if (File.Exists(target)) CheckFile(target, 4 * 1024 * 1024);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.WriteThrough, UnixCreateMode = PrivateFile
            }))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
            SyncDirectory(Path.GetDirectoryName(target)!);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal void Remove(string relative, int maximumBytes = 256 * 1024)
    {
        var path = Resolve(relative);
        CheckFile(path, maximumBytes);
        File.Delete(path);
        SyncDirectory(Path.GetDirectoryName(path)!);
    }

    internal void EnsureGeneration(string generation)
    {
        RequireGeneration(generation);
        if (Directory.GetDirectories(Resolve("generations")).Length >= 64 && !Directory.Exists(Resolve("generations/" + generation)))
            throw new InvalidOperationException("SITE_PUBLICATION_RETENTION_REQUIRED");
        EnsureDirectory("generations/" + generation);
    }

    internal void RequireReceiptCapacity()
    {
        if (Directory.GetFiles(Resolve("receipts")).Length >= 4096)
            throw new InvalidOperationException("SITE_PUBLICATION_RETENTION_REQUIRED");
    }

    internal static void RequireGeneration(string generation)
    {
        if (generation is null || generation.Length != 64 || generation.Any(c => !char.IsAsciiHexDigitLower(c))) throw Invalid();
    }

    private void EnsureDirectory(string relative)
    {
        var path = Resolve(relative);
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path, PrivateDirectory);
            SyncDirectory(Path.GetDirectoryName(path)!);
        }
        var value = Stat(path);
        if ((value.Mode & 61440) != 16384 || value.Uid != GetUid() || (value.Mode & 511) != 448) throw Invalid();
    }

    private string Resolve(string relative)
    {
        if (relative.Length == 0 || relative.Split('/').Any(part => part.Length == 0 || part is "." or ".." ||
            part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-'))) throw Invalid();
        CheckDirectoryChain(_root);
        var path = Path.Combine(_root, relative);
        var parent = Path.GetDirectoryName(path)!;
        while (parent != _root)
        {
            if (Directory.Exists(parent)) CheckDirectoryChain(parent);
            parent = Path.GetDirectoryName(parent)!;
        }
        // A dangling symlink also exists for statx, even when File.Exists returns false.
        if (Statx(-100, Encoding.UTF8.GetBytes(path + "\0"), 256, 2047, out var entry) == 0 && (entry.Mode & 61440) == 40960) throw Invalid();
        return path;
    }

    private static void CheckDirectoryChain(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            var entry = Stat(current);
            if ((entry.Mode & 61440) != 16384 || (entry.Mode & 18) != 0 ||
                entry.Uid != 0 && entry.Uid != GetUid()) throw Invalid();
            if (current == "/") break;
        }
    }

    private static void CheckFile(string path, int maximumBytes)
    {
        var entry = Stat(path);
        if ((entry.Mode & 61440) != 32768 || entry.Uid != GetUid() || entry.Links != 1 ||
            (entry.Mode & 511) != 384 || entry.Size > (ulong)maximumBytes) throw Invalid();
    }

    private static StatValue Stat(string path) => Statx(-100, Encoding.UTF8.GetBytes(path + "\0"), 256, 2047, out var value) == 0 ? value : throw Invalid();
    private static void SyncDirectory(string path)
    {
        var fd = Open(Encoding.UTF8.GetBytes(path + "\0"), 65536 | 131072 | 524288);
        if (fd < 0) throw Invalid();
        try { if (Sync(fd) != 0) throw Invalid(); }
        finally { _ = Close(fd); }
    }

    private static InvalidOperationException Invalid() => new("SITE_PUBLICATION_STATE_UNSAFE");

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatValue
    {
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Uid;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(40)] internal ulong Size;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [In] byte[] path, int flags, uint mask, out StatValue value);
    [DllImport("libc", EntryPoint = "geteuid")] private static extern uint GetUid();
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([In] byte[] path, int flags);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)] private static extern int Sync(int descriptor);
    [DllImport("libc", EntryPoint = "close")] private static extern int Close(int descriptor);
}
