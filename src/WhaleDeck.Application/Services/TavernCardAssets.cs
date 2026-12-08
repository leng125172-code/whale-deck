using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

internal enum TavernAssetFormat { Json, Png, Charx }

internal sealed class TavernCardAssets
{
    private const int MaximumFiles = 96;
    private const int MaximumExpandedBytes = 16 * 1024 * 1024;
    internal const int MaximumFileBytes = 8 * 1024 * 1024;
    internal const string PngKeyword = "chara-ext-asset_:";
    private const string Embedded = "embeded://";
    private const string PngEmbedded = "__asset:";
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _portableNames = new(StringComparer.OrdinalIgnoreCase);
    private int _bytes;

    internal IReadOnlyDictionary<string, byte[]> Files => _files;

    internal void CheckRoom(int count)
    {
        if (count is < 0 or > MaximumFileBytes || count > MaximumExpandedBytes - _bytes || _files.Count >= MaximumFiles)
            throw Invalid();
    }

    internal void Add(string path, byte[] content)
    {
        CheckRoom(content.Length);
        if (!ValidPath(path) || path.Equals("card.json", StringComparison.OrdinalIgnoreCase) ||
            _portableNames.Any(name => ParentOf(name, path) || ParentOf(path, name)) || !_portableNames.Add(path))
            throw Invalid();
        _files.Add(path, content);
        _bytes += content.Length;
    }

    internal static bool ValidPath(string path)
    {
        if (path.Length is < 1 or > 240) return false;
        var parts = path.Split('/');
        return parts.Length <= 12 && parts.All(ValidPart);
    }

    private static bool ValidPart(string part)
    {
        if (part.Length is < 1 or > 96 || part[0] is ' ' or '.' || part[^1] is ' ' or '.' ||
            part.Any(value => value is < ' ' or > '~' or '"' or '<' or '>' or '|' or ':' or '?' or '*' or '\\'))
            return false;
        var device = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
                device[3] is >= '0' and <= '9');
    }

    internal static byte[] Decode(string encoded)
    {
        if (encoded.Length > ((MaximumFileBytes + 2) / 3) * 4) throw Invalid();
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            return bytes.Length <= MaximumFileBytes ? bytes : throw Invalid();
        }
        catch (FormatException) { throw Invalid(); }
    }

    private static JsonArray? Manifest(JsonObject metadata)
    {
        if (!metadata.TryGetPropertyValue("assets", out var value)) return null;
        return value is JsonArray assets && assets.Count <= MaximumFiles ? assets : throw Invalid();
    }

    private static string Field(JsonObject item, string field)
    {
        if (item[field] is not JsonValue value || !value.TryGetValue<string>(out var result) || string.IsNullOrEmpty(result))
            throw Invalid();
        return result;
    }

    private static bool ParentOf(string parent, string path) =>
        path.Length > parent.Length && path[parent.Length] == '/' && path.StartsWith(parent, StringComparison.OrdinalIgnoreCase);

    internal void NormalizeManifest(JsonObject metadata)
    {
        var assets = Manifest(metadata);
        if (assets is null) return;
        foreach (var value in assets)
        {
            if (value is not JsonObject item) throw Invalid();
            var extension = Field(item, "ext");
            if (extension.Length > 12 || !extension.All(char.IsAsciiLetterOrDigit) ||
                Field(item, "type").Length > 64 || Field(item, "name").Length > 128)
                throw Invalid();
            var uri = Field(item, "uri");
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = uri.IndexOf(',');
                if (comma is < 12 or > 128 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                    throw Invalid();
                var mime = uri[5..(comma - 7)].Split('/');
                if (mime.Length != 2 || mime.Any(part => part.Length == 0 ||
                    part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '+' or '.'))))
                    throw Invalid();
                var content = Decode(uri[(comma + 1)..]);
                var path = AddGenerated("inline", extension, content);
                item["uri"] = Embedded + path;
                continue;
            }
            var embeddedPath = ReferencePath(uri);
            if (embeddedPath is not null)
            {
                if (!_files.ContainsKey(embeddedPath)) throw Invalid();
                item["uri"] = Embedded + embeddedPath;
                continue;
            }
            if (uri.Length > 2048 || uri.Any(char.IsControl) ||
                !(uri == "ccdefault:" || Uri.TryCreate(uri, UriKind.Absolute, out var external) &&
                    external.Scheme is "https" or "http" && external.Host.Length > 0 && external.UserInfo.Length == 0))
                throw Invalid();
        }
    }

    private string AddGenerated(string folder, string extension, byte[] content)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(content).AsSpan(0, 16));
        var path = "assets/" + folder + "/" + id + "." + extension.ToLowerInvariant();
        if (_files.TryGetValue(path, out var file))
        {
            if (!file.AsSpan().SequenceEqual(content)) throw Invalid();
        }
        else Add(path, content);
        return path;
    }

    internal byte[]? CoverFromIcon(JsonObject metadata, CancellationToken token)
    {
        var icon = Manifest(metadata)?.OfType<JsonObject>().FirstOrDefault(item =>
            Field(item, "type") == "icon" && Field(item, "name") == "main");
        var path = icon is not null ? ReferencePath(Field(icon, "uri")) : null;
        if (icon is null || path is null || !_files.TryGetValue(path, out var original) ||
            Field(icon, "ext").ToLowerInvariant() is not ("png" or "apng"))
            return null;
        return TavernPngCard.ReadImage(original, token);
    }

    internal byte[] Reformat(byte[] json, TavernAssetFormat format, byte[]? cover = null)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var metadata = root["data"]!.AsObject();
        var assets = Manifest(metadata);
        if (format == TavernAssetFormat.Charx && cover is not null)
        {
            assets ??= new JsonArray();
            if (metadata["assets"] is null) metadata["assets"] = assets;
            var icons = assets.OfType<JsonObject>().Where(item => Field(item, "type") == "icon").ToArray();
            foreach (var icon in icons.Where(item => Field(item, "uri") == "ccdefault:"))
            {
                icon["uri"] = Embedded + AddGenerated("icon", "png", cover);
                icon["ext"] = "png";
            }
            if (!icons.Any(icon => Field(icon, "name") == "main"))
                assets.Add(new JsonObject
                {
                    ["type"] = "icon", ["uri"] = Embedded + AddGenerated("icon", "png", cover), ["name"] = "main", ["ext"] = "png"
                });
        }

        var consumed = new HashSet<string>(StringComparer.Ordinal);
        var jsonAssetBudget = TavernCharacterCard.MaximumBytes - json.Length;
        if (assets is not null)
        {
            foreach (var node in assets)
            {
                if (node is not JsonObject item) throw Invalid();
                var path = ReferencePath(Field(item, "uri"));
                if (path is null) continue;
                if (!_files.TryGetValue(path, out var bytes)) throw Invalid();
                consumed.Add(path);
                if (format == TavernAssetFormat.Json)
                {
                    jsonAssetBudget -= 13 + Mime(Field(item, "ext")).Length + ((bytes.Length + 2) / 3) * 4 -
                        Field(item, "uri").Length;
                    if (jsonAssetBudget < 0) throw ExportRequiresCharx();
                }
                item["uri"] = format switch
                {
                    TavernAssetFormat.Json => "data:" + Mime(Field(item, "ext")) + ";base64," + Convert.ToBase64String(bytes),
                    TavernAssetFormat.Png => PngEmbedded + path,
                    _ => Embedded + path
                };
            }
        }
        if (format == TavernAssetFormat.Json && consumed.Count != _files.Count) throw ExportRequiresCharx();
        var result = Encoding.UTF8.GetBytes(root.ToJsonString(JsonOptions));
        if (result.Length > TavernCharacterCard.MaximumBytes) throw ExportRequiresCharx();
        return result;
    }

    private static string? ReferencePath(string uri) => uri.StartsWith(Embedded, StringComparison.Ordinal)
        ? uri[Embedded.Length..] : uri.StartsWith(PngEmbedded, StringComparison.Ordinal) ? uri[PngEmbedded.Length..] : null;

    private static string Mime(string extension) => extension.ToLowerInvariant() switch
    {
        "png" => "image/png", "apng" => "image/apng", "jpg" or "jpeg" => "image/jpeg",
        "webp" => "image/webp", "avif" => "image/avif", "gif" => "image/gif",
        "wav" => "audio/wav", "mp3" => "audio/mpeg", "ogg" => "audio/ogg", "flac" => "audio/flac",
        "mp4" => "video/mp4", "webm" => "video/webm", "json" => "application/json",
        _ => "application/octet-stream"
    };

    internal static ArgumentException ExportRequiresCharx() => new("TAVERN_CARD_EXPORT_REQUIRES_CHARX");
    private static ArgumentException Invalid() => new("TAVERN_CARD_ASSETS_INVALID");
}
