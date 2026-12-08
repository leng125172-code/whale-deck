using System.Buffers.Binary;
using System.IO.Compression;

namespace WhaleDeck.Application.Services;

public static class TavernCharxCard
{
    public const int MaximumBytes = 24 * 1024 * 1024;
    private const int MaximumEntries = 192;

    public static bool HasSignature(ReadOnlySpan<byte> data) => data.StartsWith("PK\x03\x04"u8);

    internal static (byte[]? Json, TavernCardAssets Assets) Read(byte[] bytes, bool requireCard, CancellationToken token)
    {
        if (bytes.Length > MaximumBytes || !HasSignature(bytes)) throw Invalid();
        var entryCount = ReadDirectoryCount(bytes);
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            if (zip.Entries.Count != entryCount) throw Invalid();
            var assets = new TavernCardAssets();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            byte[]? json = null;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var directory = entry.FullName.EndsWith('/');
                var name = directory ? entry.FullName[..^1] : entry.FullName;
                var fileType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (!TavernCardAssets.ValidPath(name) || !names.Add(name) ||
                    (fileType != 0 && fileType != (directory ? 0x4000 : 0x8000)) ||
                    (entry.ExternalAttributes & 0x400) != 0)
                    throw Invalid();
                if (directory)
                {
                    if (entry.Length != 0) throw Invalid();
                    directories.Add(name);
                    continue;
                }
                var card = name == "card.json";
                if (card && !requireCard) throw Invalid();
                var limit = card ? TavernCharacterCard.MaximumBytes : TavernCardAssets.MaximumFileBytes;
                if (entry.Length > limit || entry.Length > Math.Max(128 * 1024L, entry.CompressedLength * 250))
                    throw Invalid();

                // Apply the total limit before allocating the entry's declared length.
                if (!card) assets.CheckRoom((int)entry.Length);
                var content = new byte[(int)entry.Length];
                using var input = entry.Open();
                input.ReadExactly(content);
                if (input.ReadByte() != -1 || TavernPngCard.Crc(content) != entry.Crc32) throw Invalid();
                if (card) json = content;
                else assets.Add(name, content);
            }
            foreach (var name in names)
            {
                var separator = name.IndexOf('/');
                while (separator >= 0)
                {
                    var parent = name[..separator];
                    if (names.Contains(parent) && !directories.Contains(parent)) throw Invalid();
                    separator = name.IndexOf('/', separator + 1);
                }
            }
            if (requireCard && json is not { Length: > 0 }) throw Invalid();
            return (json, assets);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException) { throw Invalid(); }
    }

    private static int ReadDirectoryCount(ReadOnlySpan<byte> bytes)
    {
        const int minimumSize = 22;
        var first = Math.Max(0, bytes.Length - minimumSize - ushort.MaxValue);
        for (var position = bytes.Length - minimumSize; position >= first; position--)
        {
            var end = bytes[position..];
            if (!end.StartsWith("PK\x05\x06"u8) ||
                BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length - minimumSize)
                continue;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != count ||
                count is 0 or > MaximumEntries || size > 1024 * 1024 || (ulong)offset + size != (ulong)position)
                throw Invalid();
            return count;
        }
        throw Invalid();
    }

    internal static byte[] Write(TavernCardAssets assets, byte[]? json = null)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (json is not null) WriteEntry(zip, "card.json", json);
            foreach (var file in assets.Files.OrderBy(item => item.Key, StringComparer.Ordinal))
                WriteEntry(zip, file.Key, file.Value);
        }
        if (output.Length > MaximumBytes) throw Invalid();
        return output.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] data)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(data);
    }

    private static ArgumentException Invalid() => new("TAVERN_CHARX_INVALID");
}
