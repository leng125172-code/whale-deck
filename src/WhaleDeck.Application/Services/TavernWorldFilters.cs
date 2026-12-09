using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldFilterBinding(int Uid, bool IsExclude, Guid[] CharacterIds, string[] TagNames, bool MapImported = false,
    Guid[]? TagIds = null);
public sealed record TavernWorldTagReference(Guid Id, string? Name, bool Active);
public sealed record TavernWorldCharacterReference(Guid Id, string? Name, bool Available);
public sealed record TavernWorldFilterContext(Guid[] KnownCharacterIds, Guid[] KnownTagIds, Guid[] CurrentTagIds, string ReferenceHash = "")
{
    public static TavernWorldFilterContext Empty { get; } = new([], [], []);
}
public sealed record TavernWorldLocalFilter(bool IsExclude, Guid[] CharacterIds, Guid[] TagIds, bool MappedUpstream);

public static class TavernWorldFilters
{
    private static readonly string[] ImportedFields = ["characterFilter", "character_filter"];
    private static readonly string[] ImportedLists = ["names", "tags"];
    public const string Field = "whaledeckCharacterFilter";
    public const int MaximumReferences = 64;
    public const int MaximumRegistryRows = 8192;
    public const int MaximumSnapshotReferences = 8192;

    public static TavernWorldFilterBinding[]? NormalizeBindings(TavernWorldBookDraft draft, TavernWorldFilterBinding[]? bindings)
    {
        if (bindings is null) return null;
        if (bindings.Length > TavernWorldBooks.MaximumEntries || bindings.Any(item => item is null) ||
            bindings.Select(item => item.Uid).Distinct().Count() != bindings.Length)
            throw Invalid();
        var entries = draft.Entries!.Select(entry => entry.Uid).ToHashSet();
        foreach (var binding in bindings)
        {
            if (!entries.Contains(binding.Uid) || binding.CharacterIds is not { Length: <= MaximumReferences } characters ||
                characters.Any(id => id == Guid.Empty) || characters.Distinct().Count() != characters.Length ||
                binding.TagNames is not { Length: <= MaximumReferences } ||
                binding.TagIds is { } tags && (tags.Length + binding.TagNames.Length > MaximumReferences ||
                    tags.Any(id => id == Guid.Empty) || tags.Distinct().Count() != tags.Length)) throw Invalid();
        }
        return bindings.Select(binding =>
        {
            var names = binding.TagNames.Select(name => name?.Trim() ?? "").ToArray();
            if (names.Any(name => !TavernCharacters.IsLibraryTag(name)) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
                throw Invalid();
            return binding with { TagNames = names, TagIds = binding.TagIds ?? [] };
        }).ToArray();
    }

    public static JsonElement Write(JsonElement? source, TavernWorldFilterBinding selection, Guid[] tags)
    {
        var root = source is { ValueKind: JsonValueKind.Object } value
            ? JsonNode.Parse(value.GetRawText())!.AsObject() : new JsonObject();
        var local = root[Field] is JsonObject current ? (JsonObject)current.DeepClone() : new JsonObject();
        local["version"] = 1; local["isExclude"] = selection.IsExclude;
        local["characterIds"] = JsonSerializer.SerializeToNode(selection.CharacterIds);
        local["tagIds"] = JsonSerializer.SerializeToNode(tags);
        local["mappedUpstream"] = selection.MapImported;
        root[Field] = local;
        return JsonSerializer.SerializeToElement(root);
    }

    public static bool TryRead(JsonElement? source, out TavernWorldLocalFilter? filter)
    {
        filter = null;
        if (Get(source, Field) is not { } local) return true;
        try
        {
            if (local.ValueKind != JsonValueKind.Object || Get(local, "version") is not { ValueKind: JsonValueKind.Number } version ||
                !version.TryGetInt32(out var number) || number != 1) return false;
            filter = new(Flag(local, "isExclude"), Ids(local, "characterIds"), Ids(local, "tagIds"), Flag(local, "mappedUpstream"));
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    public static Func<JsonElement?, string?> Compile(Guid characterId, TavernWorldFilterContext context, string mode)
    {
        var characters = context.KnownCharacterIds.Append(characterId).ToHashSet();
        var known = context.KnownTagIds.ToHashSet();
        var current = context.CurrentTagIds.ToHashSet();
        return source => Evaluate(source, characterId, characters, known, current, mode);
    }

    private static string? Evaluate(JsonElement? source, Guid characterId, HashSet<Guid> knownCharacters,
        HashSet<Guid> knownTags, HashSet<Guid> currentTags, string mode)
    {
        if (Get(source, "triggers") is { ValueKind: not JsonValueKind.Null } triggers)
        {
            if (triggers.ValueKind != JsonValueKind.Array || triggers.GetArrayLength() > 128 ||
                triggers.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || item.GetString()!.Length > 120))
                return "invalid-filter";
            if (triggers.GetArrayLength() > 0 && !triggers.EnumerateArray().Any(item => item.GetString() == mode))
                return "generation-filtered";
        }
        if (!TryRead(source, out var local)) return "invalid-filter";
        if (HasImportedFilter(source) && local?.MappedUpstream != true) return "requires-filter-mapping";
        if (local is null) return null;
        if (local.CharacterIds.Any(id => !knownCharacters.Contains(id)) ||
            local.TagIds.Any(id => !knownTags.Contains(id))) return "requires-filter-mapping";
        if (local.CharacterIds.Length > 0 && (local.IsExclude == local.CharacterIds.Contains(characterId))) return "character-filtered";
        if (local.TagIds.Length > 0 && (local.IsExclude == local.TagIds.Any(currentTags.Contains))) return "tag-filtered";
        return null;
    }

    private static bool HasImportedFilter(JsonElement? source)
    {
        foreach (var key in ImportedFields)
        {
            if (Get(source, key) is not { ValueKind: not JsonValueKind.Null } value) continue;
            if (value.ValueKind != JsonValueKind.Object) return true;
            foreach (var name in ImportedLists)
                if (Get(value, name) is { ValueKind: not JsonValueKind.Null } array &&
                    (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 0)) return true;
        }
        return false;
    }

    private static Guid[] Ids(JsonElement source, string name)
    {
        if (Get(source, name) is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() > MaximumReferences) throw Invalid();
        var ids = new List<Guid>();
        foreach (var value in array.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || !Guid.TryParseExact(value.GetString(), "D", out var id) || id == Guid.Empty || ids.Contains(id)) throw Invalid();
            ids.Add(id);
        }
        return ids.ToArray();
    }

    private static bool Flag(JsonElement source, string name) => Get(source, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value
        ? value.GetBoolean() : throw Invalid();
    private static JsonElement? Get(JsonElement? source, string name) => source is { ValueKind: JsonValueKind.Object } value &&
        value.TryGetProperty(name, out var result) ? result : null;
    public static ArgumentException Invalid() => new("TAVERN_WORLD_FILTER_INVALID");
}
