using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

internal static class WorkspaceIdeSocket
{
    private const int PathOnly = 0x200000;
    private const int NoFollow = 0x20000;
    private const int Directory = 0x10000;
    private const int CloseOnExec = 0x80000;
    private const int EmptyPath = 0x1000;
    private const int MetadataMask = 0x0b; // type, mode and uid
    private const int DirectoryType = 0x4000;
    private const int SymlinkType = 0xa000;
    private const int SocketType = 0xc000;
    private const int TypeMask = 0xf000;
    private const uint WorkspaceUid = 10001;

    internal static async ValueTask<Stream> ConnectAsync(WorkspaceSessionTarget target, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
        using var workspace = OpenWorkspace(target.WorkspaceId);
        var serviceSocket = target.Kind == "preview" || target.Name == WorkspaceIdeRoutes.LocalIdeName;
        using var preview = serviceSocket && target.RunId is { } run
            ? OpenDirectory(workspace, PreviewDirectory(run)) : null;
        if (serviceSocket && preview is null) throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
        using var endpoint = OpenEndpoint(preview ?? workspace, target.InstanceId);

        var socket = new Socket(AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            // Linux resolves this magic link against the already-open socket
            // inode. Replacing the pathname cannot redirect this connection.
            var descriptor = endpoint.DangerousGetHandle().ToInt32();
            await socket.ConnectAsync(new UnixDomainSocketEndPoint($"/proc/self/fd/{descriptor}"), token);
            RequirePeer(socket);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static Guid? ActiveInstance(Guid workspaceId)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            using var workspace = OpenWorkspace(workspaceId);
            return ReadActive(workspace, "active");
        }
        catch (IOException)
        {
            return null;
        }
    }

    internal static Guid? ActivePreview(Guid workspaceId, Guid run, int slot)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            using var workspace = OpenWorkspace(workspaceId);
            using var preview = OpenDirectory(workspace, PreviewDirectory(run));
            return ReadActive(preview, FormattableString.Invariant($"active-{slot}"));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static Guid? ReadActive(SafeFileHandle directory, string link)
    {
        using var active = Require(OpenAt(directory, Name(link), PathOnly | NoFollow | CloseOnExec), SymlinkType, 0);
        // Read the link through its descriptor, then validate the instance UUID.
        var value = new byte[33];
        if (ReadLinkAt(active, [0], value, (nuint)value.Length) != 32) return null;
        var name = Encoding.ASCII.GetString(value, 0, 32);
        if (!Guid.TryParseExact(name, "N", out var instance) || instance == Guid.Empty || instance.ToString("N") != name)
            return null;
        using var endpoint = OpenEndpoint(directory, instance);
        return instance;
    }

    private static string PreviewDirectory(Guid run) => $"preview-{run:N}";

    private static SafeFileHandle OpenWorkspace(Guid workspaceId)
    {
        using var run = OpenDirectory("/run");
        // The Agent owns the shared directory. The registry and per-workspace
        // directory below it must be owned by root and protected from writes.
        using var whaledeck = OpenAt(run, Name("whaledeck"), PathOnly | NoFollow | Directory | CloseOnExec);
        if (whaledeck.IsInvalid) throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
        using var root = OpenDirectory(whaledeck, "workspace-ide");
        return OpenDirectory(root, workspaceId.ToString("N"));
    }

    private static SafeFileHandle OpenEndpoint(SafeFileHandle workspace, Guid instance) =>
        Require(OpenAt(workspace, Name(instance.ToString("N") + ".sock"), PathOnly | NoFollow | CloseOnExec),
            SocketType, WorkspaceUid);

    private static SafeFileHandle OpenDirectory(string path) =>
        Require(Open(Name(path), PathOnly | NoFollow | Directory | CloseOnExec), DirectoryType, 0);

    private static SafeFileHandle OpenDirectory(SafeFileHandle parent, string name) =>
        Require(OpenAt(parent, Name(name), PathOnly | NoFollow | Directory | CloseOnExec), DirectoryType, 0);

    private static SafeFileHandle Require(SafeFileHandle handle, int type, uint owner)
    {
        if (!handle.IsInvalid && Statx(handle, [0], EmptyPath, MetadataMask, out var info) == 0 &&
            (info.Mask & MetadataMask) == MetadataMask && (info.Mode & TypeMask) == type && info.Uid == owner &&
            (type != DirectoryType || (info.Mode & 0x12) == 0) &&
            (type != SocketType || (info.Mode & 0x187) == 0x180))
            return handle;
        handle.Dispose();
        throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
    }

    private static void RequirePeer(Socket socket)
    {
        var size = Marshal.SizeOf<PeerCredentials>();
        if (GetSocketOption(socket.SafeHandle, 1, 17, out var credentials, ref size) != 0 ||
            size != Marshal.SizeOf<PeerCredentials>() || credentials.Uid != WorkspaceUid)
            throw new IOException("WORKSPACE_IDE_SOCKET_PEER_REJECTED");
    }

    private static byte[] Name(string path) => Encoding.UTF8.GetBytes(path + '\0');

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct SocketMetadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PeerCredentials
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true)]
    private static extern SafeFileHandle Open(byte[] path, int flags);

    [DllImport("libc", EntryPoint = "openat", ExactSpelling = true)]
    private static extern SafeFileHandle OpenAt(SafeFileHandle parent, byte[] name, int flags);

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int Statx(SafeFileHandle handle, byte[] name, int flags,
        uint mask, out SocketMetadata result);

    [DllImport("libc", EntryPoint = "readlinkat", ExactSpelling = true)]
    private static extern nint ReadLinkAt(SafeFileHandle handle, byte[] name, [Out] byte[] output, nuint length);

    [DllImport("libc", EntryPoint = "getsockopt", ExactSpelling = true)]
    private static extern int GetSocketOption(SafeSocketHandle socket, int level, int option, out PeerCredentials credentials, ref int length);
}
