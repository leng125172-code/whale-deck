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
    private const int SocketType = 0xc000;
    private const int TypeMask = 0xf000;
    private const uint WorkspaceUid = 10001;

    internal static async ValueTask<Stream> ConnectAsync(WorkspaceSessionTarget target, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
        using var run = OpenDirectory("/run");
        // The Agent owns the shared /run/whaledeck directory. The separate
        // workspace-ide root and each instance registration below it are root-owned.
        using var whaledeck = OpenAt(run, Name("whaledeck"), PathOnly | NoFollow | Directory | CloseOnExec);
        if (whaledeck.IsInvalid) throw new IOException("WORKSPACE_IDE_SOCKET_UNAVAILABLE");
        using var root = OpenDirectory(whaledeck, "workspace-ide");
        using var workspace = OpenDirectory(root, target.WorkspaceId.ToString("N"));
        using var endpoint = Require(OpenAt(workspace, Name(target.InstanceId.ToString("N") + ".sock"),
            PathOnly | NoFollow | CloseOnExec), SocketType, WorkspaceUid);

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

    private static SafeFileHandle OpenDirectory(string path) =>
        Require(Open(Name(path), PathOnly | NoFollow | Directory | CloseOnExec), DirectoryType, 0);

    private static SafeFileHandle OpenDirectory(SafeFileHandle parent, string name) =>
        Require(OpenAt(parent, Name(name), PathOnly | NoFollow | Directory | CloseOnExec), DirectoryType, 0);

    private static SafeFileHandle Require(SafeFileHandle handle, int type, uint owner)
    {
        if (!handle.IsInvalid && Statx(handle, [0], EmptyPath, MetadataMask, out var info) == 0 &&
            (info.Mask & MetadataMask) == MetadataMask && (info.Mode & TypeMask) == type && info.Uid == owner &&
            (type == DirectoryType ? (info.Mode & 0x12) == 0 : (info.Mode & 0x187) == 0x180))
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

    [DllImport("libc", EntryPoint = "getsockopt", ExactSpelling = true)]
    private static extern int GetSocketOption(SafeSocketHandle socket, int level, int option, out PeerCredentials credentials, ref int length);
}
