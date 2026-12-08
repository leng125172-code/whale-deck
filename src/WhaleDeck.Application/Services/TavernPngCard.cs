using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace WhaleDeck.Application.Services;

public static class TavernPngCard
{
    public const int MaximumBytes = 12 * 1024 * 1024;
    public const int MaximumImageBytes = 8 * 1024 * 1024;
    private const int MaximumRasterBytes = 64 * 1024 * 1024;
    private const int MaximumFrames = 120;
    private const int MaximumChunks = 8192;
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    public static bool HasSignature(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Signature);
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320u : 0);
        return value;
    }).ToArray();
    private static readonly Pass[] Adam7 =
        [new(0, 0, 8, 8), new(4, 0, 8, 8), new(0, 4, 4, 8), new(2, 0, 4, 4),
            new(0, 2, 2, 4), new(1, 0, 2, 2), new(0, 1, 1, 2)];
    private static readonly Pass[] Linear = [new(0, 0, 1, 1)];

    internal static (byte[] Metadata, byte[] Image, bool UsesV3Keyword, TavernCardAssets Assets) Read(ReadOnlySpan<byte> bytes, CancellationToken token) =>
        Read(bytes, readCard: true, token);

    internal static byte[] ReadImage(ReadOnlySpan<byte> bytes, CancellationToken token) => Read(bytes, readCard: false, token).Image;

    // Input is the canonical, validated image created by Reader.FinishImage.
    internal static byte[] StillImage(byte[] bytes)
    {
        MemoryStream? filtered = null;
        for (var offset = Signature.Length; offset < bytes.Length;)
        {
            var chunk = bytes.AsSpan(offset, (int)Number(bytes.AsSpan(offset)) + 12);
            var type = chunk.Slice(4, 4);
            if (type.SequenceEqual("acTL"u8))
            {
                filtered = new MemoryStream();
                filtered.Write(bytes.AsSpan(0, offset));
            }
            else if (!type.SequenceEqual("fcTL"u8) && !type.SequenceEqual("fdAT"u8))
                filtered?.Write(chunk);
            offset += chunk.Length;
        }
        using (filtered) return filtered?.ToArray() ?? bytes;
    }

    private static (byte[] Metadata, byte[] Image, bool UsesV3Keyword, TavernCardAssets Assets) Read(
        ReadOnlySpan<byte> bytes, bool readCard, CancellationToken token)
    {
        if (bytes.Length > MaximumBytes || !HasSignature(bytes))
            throw Invalid();
        using var reader = new Reader(readCard);
        var offset = Signature.Length;
        for (var count = 0; count < MaximumChunks && offset < bytes.Length; count++)
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length - offset < 12)
                throw Invalid();
            var length = Number(bytes[offset..]);
            if (length > bytes.Length - offset - 12)
                throw Invalid();
            var size = (int)length;
            var type = bytes.Slice(offset + 4, 4);
            var payload = bytes.Slice(offset + 8, size);
            var name = Encoding.ASCII.GetString(type);
            if (!name.All(char.IsAsciiLetter) || !char.IsAsciiLetterUpper(name[2]) ||
                Crc(bytes.Slice(offset + 4, size + 4)) != Number(bytes[(offset + size + 8)..]))
                throw Invalid();
            offset += size + 12;
            if (count == 0 && name != "IHDR")
                throw Invalid();
            if (name == "IEND")
            {
                if (size != 0 || offset != bytes.Length)
                    throw Invalid();
                return reader.Finish(token);
            }
            reader.Accept(name, payload);
        }
        throw Invalid();
    }

    internal static byte[] Write(byte[]? image, byte[] json, bool version3, TavernCardAssets? assets = null)
    {
        image ??= DefaultImage();
        // Stored images are normalized by Read; the only edit here is adding card data before IEND.
        using var output = new MemoryStream();
        output.Write(image.AsSpan(0, image.Length - 12));
        var keyword = version3 ? "ccv3\0" : "chara\0";
        Chunk(output, "tEXt"u8, Encoding.ASCII.GetBytes(keyword + Convert.ToBase64String(json)));
        if (assets is not null)
        {
            foreach (var asset in assets.Files.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var key = TavernCardAssets.PngKeyword + asset.Key;
                if (key.Length > 79 || key.Contains("  ", StringComparison.Ordinal) ||
                    output.Length + key.Length + 25 + ((asset.Value.Length + 2) / 3) * 4 > MaximumBytes)
                    throw TavernCardAssets.ExportRequiresCharx();
                Chunk(output, "tEXt"u8, Encoding.ASCII.GetBytes(key + "\0" + Convert.ToBase64String(asset.Value)));
            }
        }
        Chunk(output, "IEND"u8, []);
        if (output.Length > MaximumBytes) throw TavernCardAssets.ExportRequiresCharx();
        return output.ToArray();
    }

    private static byte[] DefaultImage()
    {
        using var output = new MemoryStream();
        using var pixels = new MemoryStream();
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 1);
        header[8] = 8;
        header[9] = 6;
        using (var compression = new ZLibStream(pixels, CompressionLevel.Fastest, leaveOpen: true))
            compression.Write(new byte[5]);
        output.Write(Signature);
        Chunk(output, "IHDR"u8, header);
        Chunk(output, "IDAT"u8, pixels.ToArray());
        Chunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private sealed class Reader(bool readCard) : IDisposable
    {
        private readonly MemoryStream _defaultData = new();
        private readonly List<Frame> _frames = [];
        private readonly TavernCardAssets _assets = new();
        private byte[]? _header, _palette, _transparency, _animation, _v2, _v3, _gamma, _srgb, _chromaticity;
        private bool _defaultStarted, _defaultClosed;
        private uint _nextSequence;
        private Frame? _deferred;

        public void Accept(string name, ReadOnlySpan<byte> data)
        {
            if (_defaultStarted && name != "IDAT") _defaultClosed = true;
            switch (name)
            {
                case "IHDR":
                    if (_header is not null || data.Length != 13 || data[10] != 0 || data[11] != 0 || data[12] > 1)
                        throw Invalid();
                    var width = Number(data);
                    var height = Number(data[4..]);
                    if (width is 0 or > 4096 || height is 0 or > 4096 || width * height > 4194304)
                        throw Invalid();
                    _ = BitsPerPixel(data[8], data[9]);
                    _header = data.ToArray();
                    break;
                case "PLTE":
                    if (_defaultStarted || _palette is not null || _transparency is not null || data.Length is 0 or > 768 ||
                        data.Length % 3 != 0 || _header![9] is 0 or 4 ||
                        (_header[9] == 3 && data.Length / 3 > 1 << _header[8]))
                        throw Invalid();
                    _palette = data.ToArray();
                    break;
                case "tRNS":
                    if (_defaultStarted || _transparency is not null || !ValidTransparency(data, _header!, _palette))
                        throw Invalid();
                    _transparency = data.ToArray();
                    break;
                case "gAMA":
                    if (_defaultStarted || _palette is not null || _gamma is not null || data.Length != 4 || Number(data) == 0)
                        throw Invalid();
                    _gamma = data.ToArray();
                    break;
                case "sRGB":
                    if (_defaultStarted || _palette is not null || _srgb is not null || data.Length != 1 || data[0] > 3)
                        throw Invalid();
                    _srgb = data.ToArray();
                    break;
                case "cHRM":
                    if (_defaultStarted || _palette is not null || _chromaticity is not null || data.Length != 32)
                        throw Invalid();
                    _chromaticity = data.ToArray();
                    break;
                case "acTL":
                    if (_defaultStarted || _animation is not null || data.Length != 8 || Number(data) is 0 or > MaximumFrames)
                        throw Invalid();
                    _animation = data.ToArray();
                    break;
                case "fcTL":
                    AddFrame(data);
                    break;
                case "IDAT":
                    if (_defaultClosed || (_header![9] == 3 && _palette is null))
                        throw Invalid();
                    _defaultStarted = true;
                    _defaultData.Write(data);
                    break;
                case "fdAT":
                    if (!_defaultStarted || _deferred?.Payload is null || data.Length < 4 || Number(data) != _nextSequence++)
                        throw Invalid();
                    _deferred.Payload.Write(data[4..]);
                    break;
                case "tEXt":
                    if (readCard) ReadCardText(data);
                    break;
                default:
                    if (char.IsAsciiLetterUpper(name[0])) throw Invalid();
                    break;
            }
        }

        private void AddFrame(ReadOnlySpan<byte> data)
        {
            if (_animation is null || (uint)_frames.Count >= Number(_animation) || data.Length != 26 ||
                Number(data) != _nextSequence++ || data[24] > 2 || data[25] > 1 ||
                (!_defaultStarted && _frames.Count != 0) || _deferred?.Payload?.Length == 0)
                throw Invalid();
            var width = Number(data[4..]);
            var height = Number(data[8..]);
            var x = Number(data[12..]);
            var y = Number(data[16..]);
            var canvasWidth = Number(_header!);
            var canvasHeight = Number(_header!.AsSpan(4));
            if (width == 0 || height == 0 || width > canvasWidth || height > canvasHeight ||
                x > canvasWidth - width || y > canvasHeight - height ||
                (!_defaultStarted && (width != canvasWidth || height != canvasHeight)))
                throw Invalid();
            _deferred = new Frame(data.ToArray(), _defaultStarted ? new MemoryStream() : null);
            _frames.Add(_deferred);
        }

        private void ReadCardText(ReadOnlySpan<byte> data)
        {
            var separator = data.IndexOf((byte)0);
            if (separator <= 0 || separator > 79)
            {
                if (data.StartsWith("chara-ext-asset_:"u8)) throw Invalid();
                return;
            }
            var keyword = Encoding.Latin1.GetString(data[..separator]);
            if (keyword.StartsWith(TavernCardAssets.PngKeyword, StringComparison.OrdinalIgnoreCase))
            {
                _assets.Add(keyword[TavernCardAssets.PngKeyword.Length..],
                    TavernCardAssets.Decode(Encoding.ASCII.GetString(data[(separator + 1)..])));
                return;
            }
            var version3 = keyword.Equals("ccv3", StringComparison.OrdinalIgnoreCase);
            if (!version3 && !keyword.Equals("chara", StringComparison.OrdinalIgnoreCase)) return;
            if (version3 ? _v3 is not null : _v2 is not null) throw Invalid();
            var encoded = data[(separator + 1)..].ToArray();
            if (version3) _v3 = encoded;
            else _v2 = encoded;
        }

        public (byte[] Metadata, byte[] Image, bool UsesV3Keyword, TavernCardAssets Assets) Finish(CancellationToken token)
        {
            var json = readCard ? ReadMetadata() : [];
            return (json, FinishImage(token), _v3 is not null, _assets);
        }

        private byte[] ReadMetadata()
        {
            var selected = _v3 ?? _v2 ?? throw new ArgumentException("TAVERN_PNG_CARD_MISSING");
            if (selected.Length > ((TavernCharacterCard.MaximumBytes + 2) / 3) * 4)
                throw Invalid();
            byte[] json;
            try { json = Convert.FromBase64String(Encoding.ASCII.GetString(selected)); }
            catch (FormatException) { throw Invalid(); }
            if (json.Length is 0 or > TavernCharacterCard.MaximumBytes) throw Invalid();
            return json;
        }

        private byte[] FinishImage(CancellationToken token)
        {
            if (!_defaultStarted || _defaultData.Length == 0 ||
                (_animation is not null && (uint)_frames.Count != Number(_animation)))
                throw Invalid();
            var header = _header ?? throw Invalid();
            var remaining = MaximumRasterBytes;
            using var output = new MemoryStream();
            output.Write(Signature);
            Chunk(output, "IHDR"u8, header);
            if (_chromaticity is not null) Chunk(output, "cHRM"u8, _chromaticity);
            if (_gamma is not null) Chunk(output, "gAMA"u8, _gamma);
            if (_srgb is not null) Chunk(output, "sRGB"u8, _srgb);
            if (_palette is not null) Chunk(output, "PLTE"u8, _palette);
            if (_transparency is not null) Chunk(output, "tRNS"u8, _transparency);
            if (_animation is not null) Chunk(output, "acTL"u8, _animation);
            uint sequence = 0;
            if (_frames.Count > 0 && _frames[0].Payload is null)
            {
                Chunk(output, "fcTL"u8, _frames[0].Control);
                sequence++;
            }
            Chunk(output, "IDAT"u8, Normalize(_defaultData, (int)Number(header), (int)Number(header.AsSpan(4)),
                header, (_palette?.Length ?? 0) / 3, ref remaining, token));
            foreach (var frame in _frames)
            {
                if (frame.Payload is null) continue;
                BinaryPrimitives.WriteUInt32BigEndian(frame.Control, sequence++);
                Chunk(output, "fcTL"u8, frame.Control);
                var normalized = Normalize(frame.Payload, (int)Number(frame.Control.AsSpan(4)), (int)Number(frame.Control.AsSpan(8)),
                    header, (_palette?.Length ?? 0) / 3, ref remaining, token);
                var payload = new byte[normalized.Length + 4];
                BinaryPrimitives.WriteUInt32BigEndian(payload, sequence++);
                normalized.CopyTo(payload, 4);
                Chunk(output, "fdAT"u8, payload);
                if (output.Length > MaximumImageBytes) throw Invalid();
            }
            Chunk(output, "IEND"u8, []);
            if (output.Length > MaximumImageBytes) throw Invalid();
            return output.ToArray();
        }

        public void Dispose()
        {
            _defaultData.Dispose();
            foreach (var frame in _frames) frame.Payload?.Dispose();
        }
    }

    private static byte[] Normalize(MemoryStream packed, int width, int height, byte[] header, int paletteSize,
        ref int remaining, CancellationToken token)
    {
        if (packed.Length < 6) throw Invalid();
        packed.Position = 0;
        try
        {
            using var input = new ZLibStream(packed, CompressionMode.Decompress, leaveOpen: true);
            using var output = new MemoryStream();
            var bits = BitsPerPixel(header[8], header[9]);
            var stride = (bits + 7) / 8;
            uint a = 1, b = 0;
            using (var encoder = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                foreach (var pass in header[12] == 0 ? Linear : Adam7)
                {
                    if (width <= pass.X || height <= pass.Y) continue;
                    var columns = (width - pass.X + pass.Dx - 1) / pass.Dx;
                    var rows = (height - pass.Y + pass.Dy - 1) / pass.Dy;
                    var line = (columns * bits + 7) / 8;
                    remaining -= rows * (line + 1);
                    if (remaining < 0) throw Invalid();
                    var current = new byte[line + 1];
                    var previous = new byte[line + 1];
                    for (var row = 0; row < rows; row++)
                    {
                        token.ThrowIfCancellationRequested();
                        input.ReadExactly(current);
                        if (current[0] > 4) throw Invalid();
                        encoder.Write(current);
                        foreach (var value in current)
                        {
                            a = (a + value) % 65521;
                            b = (b + a) % 65521;
                        }
                        if (header[9] != 3) continue;
                        Unfilter(current.AsSpan(1), previous.AsSpan(1), current[0], stride);
                        for (var sample = 0; sample < columns; sample++)
                        {
                            var bit = sample * bits;
                            var value = (current[1 + bit / 8] >> (8 - bits - bit % 8)) & ((1 << bits) - 1);
                            if (value >= paletteSize) throw Invalid();
                        }
                        (current, previous) = (previous, current);
                    }
                }
                if (input.ReadByte() != -1 || Number(packed.GetBuffer().AsSpan((int)packed.Length - 4)) != ((b << 16) | a))
                    throw Invalid();
            }
            return output.ToArray();
        }
        catch (Exception error) when (error is IOException or InvalidDataException) { throw Invalid(); }
    }

    private static void Unfilter(Span<byte> row, ReadOnlySpan<byte> previous, int filter, int stride)
    {
        for (var index = 0; index < row.Length; index++)
        {
            var left = index >= stride ? row[index - stride] : 0;
            var above = previous[index];
            var corner = index >= stride ? previous[index - stride] : 0;
            row[index] = unchecked((byte)(row[index] + (filter switch
            {
                1 => left, 2 => above, 3 => (left + above) / 2,
                4 => Paeth(left, above, corner), _ => 0
            })));
        }
    }

    private static int Paeth(int left, int above, int corner)
    {
        var value = left + above - corner;
        var dl = Math.Abs(value - left);
        var da = Math.Abs(value - above);
        var dc = Math.Abs(value - corner);
        return dl <= da && dl <= dc ? left : da <= dc ? above : corner;
    }

    private static bool ValidTransparency(ReadOnlySpan<byte> data, byte[] header, byte[]? palette)
    {
        var maximum = (1 << header[8]) - 1;
        return header[9] switch
        {
            0 => data.Length == 2 && BinaryPrimitives.ReadUInt16BigEndian(data) <= maximum,
            2 => data.Length == 6 && BinaryPrimitives.ReadUInt16BigEndian(data) <= maximum &&
                 BinaryPrimitives.ReadUInt16BigEndian(data[2..]) <= maximum &&
                 BinaryPrimitives.ReadUInt16BigEndian(data[4..]) <= maximum,
            3 => palette is not null && data.Length > 0 && data.Length <= palette.Length / 3,
            _ => false
        };
    }

    private static int BitsPerPixel(byte depth, byte color) => (color, depth) switch
    {
        (0, 1 or 2 or 4 or 8 or 16) => depth, (2, 8 or 16) => depth * 3,
        (3, 1 or 2 or 4 or 8) => depth, (4, 8 or 16) => depth * 2,
        (6, 8 or 16) => depth * 4, _ => throw Invalid()
    };

    private static uint Number(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
    internal static uint Crc(ReadOnlySpan<byte> data, uint initial = uint.MaxValue)
    {
        foreach (var value in data) initial = CrcTable[(initial ^ value) & 255] ^ (initial >> 8);
        return ~initial;
    }

    private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> field = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(field, data.Length);
        output.Write(field);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(field, Crc(data, ~Crc(type)));
        output.Write(field);
    }

    private sealed record Frame(byte[] Control, MemoryStream? Payload);
    private readonly record struct Pass(int X, int Y, int Dx, int Dy);
    private static ArgumentException Invalid() => new("TAVERN_CHARACTER_PNG_INVALID");
}
