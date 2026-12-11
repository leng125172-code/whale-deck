using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

// Immutable, pinned data; no network, filesystem paths or executable preset metadata.
public sealed class TavernBuiltinTemplateCatalog : ITavernTemplateCatalog
{
    public const string Revision = "7e8663cd9c184a550b37238218bdd32c6efc68e9";
    private readonly Dictionary<Guid, (TavernTemplateCatalogEntry Entry, byte[] Bytes)> entries = [];

    public TavernBuiltinTemplateCatalog()
    {
        using var stream = typeof(TavernBuiltinTemplateCatalog).Assembly.GetManifestResourceStream("WhaleDeck.TavernTemplateCatalog.json")
            ?? throw Invalid();
        using var document = JsonDocument.Parse(stream, new() { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.GetProperty("revision").GetString() != Revision) throw Invalid();
        foreach (var row in root.GetProperty("entries").EnumerateArray())
        {
            var kind = row.GetProperty("kind").GetString()!;
            var path = row.GetProperty("path").GetString()!;
            var name = row.GetProperty("name").GetString()!;
            if (kind is not ("context" or "instruct" or "sysprompt") || path != "default/content/presets/" + kind + "/" + name + ".json") throw Invalid();
            var bytes = Encoding.UTF8.GetBytes(row.GetProperty("source").GetString()!);
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var id = Guid.ParseExact(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("SillyTavern/" + path)))[..32], "N");
            if (sha != row.GetProperty("sha256").GetString() || id != row.GetProperty("id").GetGuid()) throw Invalid();
            var parsedName = kind switch
            {
                "context" => TavernTemplatePresetJson.ReadContext(id, bytes).Name,
                "instruct" => TavernTemplatePresetJson.ReadInstruct(id, bytes).Name,
                _ => TavernTemplatePresetJson.ReadSystemPrompt(id, bytes).Name
            };
            if (parsedName != name || !entries.TryAdd(id, (new(id, kind, name, path, sha), bytes))) throw Invalid();
        }
        if (entries.Count != 85 || entries.Values.Count(item => item.Entry.Kind == "context") != 34 ||
            entries.Values.Count(item => item.Entry.Kind == "instruct") != 38 || entries.Values.Count(item => item.Entry.Kind == "sysprompt") != 13) throw Invalid();
    }

    public TavernTemplateCatalog Read(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new(Revision, entries.Values.Select(item => item.Entry).OrderBy(item => item.Kind, StringComparer.Ordinal)
            .ThenBy(item => item.Name, StringComparer.Ordinal).ToArray());
    }
    public byte[] Open(Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return entries.TryGetValue(id, out var item) ? item.Bytes.ToArray()
            : throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND");
    }
    private static InvalidOperationException Invalid() => new("TAVERN_TEMPLATE_CATALOG_INVALID");
}
