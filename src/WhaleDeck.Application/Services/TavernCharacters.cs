using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernCharacterDraft(
    string? Name, string? Description, string? Personality, string? Scenario,
    string? Greeting, string[]? AlternateGreetings, string? ExampleDialogue, TavernCardMetadata? Metadata = null);
public sealed record TavernCardMetadata(
    string? Creator = null, string? CharacterVersion = null, string? CreatorNotes = null, string[]? EmbeddedTags = null,
    string? SystemPrompt = null, string? PostHistoryInstructions = null);
public sealed record TavernCharacterOrganization(bool Favorite, string[] Tags);
public sealed record TavernCharacter(
    Guid Id, long Version, TavernCharacterDraft Draft, DateTimeOffset UpdatedAtUtc, TavernCharacterOrganization Organization);
public sealed record TavernCharacterSummary(Guid Id, string Name, long Version, DateTimeOffset UpdatedAtUtc,
    TavernCharacterOrganization Organization,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TokenCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TavernCharacterChatStatistics? ChatStatistics = null);
public sealed record TavernCharacterPage(TavernCharacterSummary[] Items, int? NextOffset);
public sealed record TavernCharacterListQuery(string? Search = null, int Offset = 0, int Take = 30,
    bool FavoritesOnly = false, string? Sort = null, string[]? IncludeTags = null, string[]? ExcludeTags = null,
    string? Folder = null, string? Tokenizer = null);
public enum TavernCharacterSort
{
    Name, NameDescending, Newest, Oldest, RecentlyEdited, Favorites, MostTokens, LeastTokens, RecentChats, MostChats, LeastChats
}
public sealed record TavernCharacterChatStatistics(int Conversations, DateTimeOffset? LastActivityAtUtc);
public enum TavernTokenizer { Cl100kBase, O200kBase }
public sealed record TavernCharacterTokenStatistics(string Encoding, int Permanent, int Opening, int AlternateGreetings, int ExampleDialogue)
{
    public int Total => Permanent + Opening + AlternateGreetings + ExampleDialogue;
}
public sealed record TavernCharacterFilter(string Search, int Offset, int Take, bool FavoritesOnly,
    TavernCharacterSort Sort, string[] IncludeTags, string[] ExcludeTags, string? Folder, TavernTokenizer Tokenizer);
public sealed record TavernCharacterAccess(bool Allowed, bool CanTransfer);
public sealed record TavernCardContent(string? SourceJson, byte[]? Image, byte[]? AssetArchive, bool ReplaceImage);
public sealed record TavernCharacterCopySource(Guid CharacterId, long CharacterVersion, long BindingVersion);
public sealed record TavernStoredCard(TavernCharacter Character, string? SourceJson, byte[]? Image, byte[]? AssetArchive,
    TavernWorldBook? PrimaryWorldBook = null, bool WorldBookBindingKnown = false, TavernCharacterCopySource? CopySource = null);
public sealed record SaveTavernCharacter(long ExpectedVersion, TavernCharacterDraft Draft);
public sealed record SaveTavernCharacterOrganization(long ExpectedVersion, bool Favorite, string[]? Tags);
public sealed record TavernCharacterReference(Guid Id, long ExpectedVersion);
public sealed record OrganizeTavernCharacters(TavernCharacterReference[]? Characters, bool? Favorite,
    string[]? AddTags, string[]? RemoveTags, string? TagOperation = null);
public enum TavernLibraryTagOperation { Edit, ClearAll, ClearShared, AdoptAll, AdoptExisting }
public sealed record TavernCharacterBatchChange(bool? Favorite, string[] AddTags, string[] RemoveTags, TavernLibraryTagOperation Operation);
public sealed record ChangeTavernLibraryTag(string? Tag, string? Replacement, TavernCharacterReference? OpenCharacter);
public sealed record TavernLibraryTagResult(int Affected, TavernCharacterSummary? UpdatedCharacter, TavernLibraryLayout Layout);
public sealed record CopyTavernCharacter(Guid Id, long SourceVersion, string Name);
public sealed record ImportTavernCharacterLink(string? Url);
public sealed record TavernCardDownload(byte[] Card, byte[]? Portrait = null);

public interface ITavernCardLinkSource
{
    Task<TavernCardDownload> DownloadAsync(string? url, CancellationToken token);
}

public interface ITavernCharacterRepository
{
    Task<TavernCharacterPage> ListAsync(string owner, TavernCharacterFilter filter, CancellationToken token);
    Task<string[]> ListTagsAsync(string owner, string search, CancellationToken token);
    Task<TavernCharacter?> FindAsync(string owner, Guid id, CancellationToken token);
    Task<TavernCharacterTokenStatistics> TokenStatisticsAsync(string owner, Guid id, TavernTokenizer tokenizer, CancellationToken token);
    Task<TavernCharacterChatStatistics> ChatStatisticsAsync(string owner, Guid id, CancellationToken token);
    Task<TavernStoredCard?> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token);
    Task<byte[]?> FindAvatarAsync(string owner, Guid id, CancellationToken token);
    Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token, TavernCardContent? card = null,
        TavernCharacterOrganization? organization = null, TavernCharacterCopySource? copySource = null,
        Func<CancellationToken, Task>? authorize = null);
    Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion, TavernCharacterDraft draft,
        DateTimeOffset now, CancellationToken token, TavernCardContent? card = null, TavernCharacterOrganization? organization = null,
        Func<CancellationToken, Task>? authorize = null);
    Task<TavernCharacter> UpdateAvatarAsync(TerminalActor actor, Guid id, long expectedVersion, byte[]? image,
        DateTimeOffset now, CancellationToken token);
    Task<TavernCharacter> UpdateOrganizationAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterOrganization organization, DateTimeOffset now, CancellationToken token);
    Task<TavernCharacterSummary[]> OrganizeAsync(TerminalActor actor, TavernCharacterReference[] characters,
        TavernCharacterBatchChange change, DateTimeOffset now, CancellationToken token);
    Task<TavernLibraryTagResult> ChangeTagAsync(TerminalActor actor, string tag, string? replacement,
        TavernCharacterReference? openCharacter, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernLibraryLayout> ReadLayoutAsync(string owner, CancellationToken token);
    Task<Dictionary<string, string>> ReadExistingTagsAsync(string owner, CancellationToken token);
    Task<TavernLibraryLayout> SaveLayoutAsync(TerminalActor actor, TavernLibraryLayout layout, DateTimeOffset now, CancellationToken token);
    Task<TavernLibraryBackup> ReadLibraryBackupAsync(string owner, CancellationToken token);
    Task<TavernLibraryRestoreResult> RestoreLibraryAsync(TerminalActor actor, RestoreTavernLibrary command, DateTimeOffset now,
        CancellationToken token);
    Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token);
}

public sealed class TavernAccessPolicy(string? groupIds, string? transferGroupIds = null)
{
    private readonly HashSet<Guid> _groups = Parse(groupIds);
    private readonly HashSet<Guid> _transferGroups = Parse(transferGroupIds);

    public bool Enabled => _groups.Count != 0;
    public bool Allows(IReadOnlyCollection<string> groups) => Matches(groups, _groups);
    public bool AllowsTransfer(IReadOnlyCollection<string> groups) => Matches(groups, _transferGroups);

    private static bool Matches(IReadOnlyCollection<string> groups, HashSet<Guid> approved) =>
        groups.Any(value => Guid.TryParseExact(value, "D", out var id) && approved.Contains(id));

    private static HashSet<Guid> Parse(string? value) => (value ?? "")
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(part => Guid.TryParseExact(part, "D", out var id) && id != Guid.Empty
            ? id : throw new InvalidOperationException("Tavern groups must be Authentik group UUIDs."))
        .ToHashSet();
}

public sealed partial class TavernCharacters(
    TavernAccessPolicy policy, IPrivilegedIdentityDirectory identities, ILoginSessionRegistry sessions,
    ITavernCharacterRepository repository, TimeProvider clock, TavernCardImportPreviews previews)
{
    public const int MaximumTags = 64;
    public async Task<bool> CanUseAsync(TerminalActor actor, CancellationToken token) =>
        (await AccessAsync(actor, token)).Allowed;

    public async Task<TavernCharacterAccess> AccessAsync(TerminalActor actor, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        if (!policy.Enabled || !await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token))
            return new(false, false);
        var identity = await identities.ResolveForPrivilegedActionAsync(actor.Subject, actor.Name, token);
        var allowed = identity.Subject == actor.Subject && identity.PermissionExpiresAtUtc > clock.GetUtcNow() &&
            policy.Allows(identity.Groups) && await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token);
        return new(allowed, allowed && policy.AllowsTransfer(identity.Groups));
    }

    public async Task<TavernCharacterPage> ListAsync(
        TerminalActor actor, TavernCharacterListQuery query, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (query.Offset < 0 || query.Offset > int.MaxValue - 100 || query.Take is < 1 or > 100)
            throw new ArgumentException("TAVERN_CHARACTER_PAGE_INVALID");
        var sort = query.Sort switch
        {
            null or "name" => TavernCharacterSort.Name,
            "name-descending" => TavernCharacterSort.NameDescending,
            "newest" => TavernCharacterSort.Newest,
            "oldest" => TavernCharacterSort.Oldest,
            "recently-edited" => TavernCharacterSort.RecentlyEdited,
            "favorites" => TavernCharacterSort.Favorites,
            "most-tokens" => TavernCharacterSort.MostTokens,
            "least-tokens" => TavernCharacterSort.LeastTokens,
            "recent-chats" => TavernCharacterSort.RecentChats,
            "most-chats" => TavernCharacterSort.MostChats,
            "least-chats" => TavernCharacterSort.LeastChats,
            _ => throw new ArgumentException("TAVERN_CHARACTER_SORT_INVALID")
        };
        var include = NormalizeTags(query.IncludeTags);
        var exclude = NormalizeTags(query.ExcludeTags);
        if (include.Intersect(exclude, StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("TAVERN_CHARACTER_FILTER_TAGS_CONFLICT");
        var folder = query.Folder is null ? null : NormalizeTags([query.Folder])[0];
        return await repository.ListAsync(actor.Subject, new(Text(query.Search?.Trim(), 120), query.Offset,
            query.Take, query.FavoritesOnly, sort, include, exclude, folder, ParseTokenizer(query.Tokenizer)), token);
    }

    public async Task<string[]> ListTagsAsync(TerminalActor actor, string? search, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await repository.ListTagsAsync(actor.Subject, Text(search?.Trim(), 80), token);
    }

    public async Task<TavernCharacter> SaveOrganizationAsync(TerminalActor actor, Guid id,
        SaveTavernCharacterOrganization command, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_SAVE_INVALID");
        return await repository.UpdateOrganizationAsync(actor, id, command.ExpectedVersion,
            new(command.Favorite, NormalizeTags(command.Tags)), clock.GetUtcNow(), token);
    }

    public async Task<TavernCharacterSummary[]> OrganizeAsync(TerminalActor actor, OrganizeTavernCharacters command,
        CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (command.Characters is not { Length: >= 1 and <= 100 } characters ||
            characters.Any(reference => reference is null || reference.Id == Guid.Empty || reference.ExpectedVersion < 1) ||
            characters.Select(reference => reference.Id).Distinct().Count() != characters.Length)
            throw new ArgumentException("TAVERN_CHARACTER_SELECTION_INVALID");

        var add = NormalizeTags(command.AddTags);
        var remove = NormalizeTags(command.RemoveTags);
        var operation = command.TagOperation switch
        {
            null or "edit" => TavernLibraryTagOperation.Edit,
            "clear-all" => TavernLibraryTagOperation.ClearAll,
            "clear-shared" => TavernLibraryTagOperation.ClearShared,
            "adopt-all" => TavernLibraryTagOperation.AdoptAll,
            "adopt-existing" => TavernLibraryTagOperation.AdoptExisting,
            _ => throw new ArgumentException("TAVERN_CHARACTER_BATCH_OPERATION_INVALID")
        };
        if (operation != TavernLibraryTagOperation.Edit && (add.Length != 0 || remove.Length != 0))
            throw new ArgumentException("TAVERN_CHARACTER_BATCH_OPERATION_INVALID");
        if (add.Intersect(remove, StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("TAVERN_CHARACTER_BATCH_TAGS_CONFLICT");
        if (operation == TavernLibraryTagOperation.Edit && command.Favorite is null && add.Length == 0 && remove.Length == 0)
            throw new ArgumentException("TAVERN_CHARACTER_SELECTION_INVALID");
        return await repository.OrganizeAsync(actor, characters, new(command.Favorite, add, remove, operation), clock.GetUtcNow(), token);
    }

    public async Task<TavernLibraryTagResult> ChangeTagAsync(TerminalActor actor, ChangeTavernLibraryTag command,
        CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (command.OpenCharacter is { } open && (open.Id == Guid.Empty || open.ExpectedVersion < 1))
            throw new ArgumentException("TAVERN_CHARACTER_SELECTION_INVALID");
        var tag = NormalizeTags([command.Tag ?? ""])[0];
        var replacement = command.Replacement is null ? null : NormalizeTags([command.Replacement])[0];
        var result = await repository.ChangeTagAsync(actor, tag, replacement, command.OpenCharacter, clock.GetUtcNow(),
            current => RequireAccessAsync(actor, current), token);
        await RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernCharacter> GetAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await FindAsync(actor.Subject, id, token);
    }

    public async Task<TavernCharacterTokenStatistics> TokenStatisticsAsync(TerminalActor actor, Guid id, string? tokenizer,
        CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await repository.TokenStatisticsAsync(actor.Subject, id, ParseTokenizer(tokenizer), token);
    }

    public async Task<TavernCharacterChatStatistics> ChatStatisticsAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await repository.ChatStatisticsAsync(actor.Subject, id, token);
    }

    private static TavernTokenizer ParseTokenizer(string? tokenizer) => tokenizer switch
    {
        null or "cl100k_base" => TavernTokenizer.Cl100kBase,
        "o200k_base" => TavernTokenizer.O200kBase,
        _ => throw new ArgumentException("TAVERN_CHARACTER_TOKENIZER_INVALID")
    };

    public async Task<byte[]?> GetAvatarAsync(TerminalActor actor, Guid id, bool still, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        var image = await repository.FindAvatarAsync(actor.Subject, id, token);
        return still && image is not null ? TavernPngCard.StillImage(image) : image;
    }

    public async Task<TavernCharacter> SaveAvatarAsync(TerminalActor actor, Guid id, long expectedVersion,
        Stream? input, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (id == Guid.Empty || expectedVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_AVATAR_INVALID");
        if (input is null)
            return await repository.UpdateAvatarAsync(actor, id, expectedVersion, null, clock.GetUtcNow(), token);

        if ((await FindAsync(actor.Subject, id, token)).Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        var bytes = await ReadUploadAsync(input, TavernPngCard.MaximumImageBytes, token);
        var image = TavernPngCard.ReadImage(bytes, token);
        await RequireAccessAsync(actor, token);
        return await repository.UpdateAvatarAsync(actor, id, expectedVersion, image, clock.GetUtcNow(), token);
    }

    public async Task<TavernCharacter> SaveAsync(
        TerminalActor actor, Guid id, SaveTavernCharacter command, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 0 || command.Draft is null)
            throw new ArgumentException("TAVERN_CHARACTER_SAVE_INVALID");
        var draft = Normalize(command.Draft) with { Metadata = NormalizeMetadata(command.Draft.Metadata) };
        var now = clock.GetUtcNow();
        var result = command.ExpectedVersion == 0
            ? await repository.CreateAsync(actor, id, draft, now, "tavern.character.create", token, authorize: current => RequireAccessAsync(actor, current))
            : await repository.UpdateAsync(actor, id, command.ExpectedVersion, draft, now, token, authorize: current => RequireAccessAsync(actor, current));
        await RequireAccessAsync(actor, token); return result;
    }

    public async Task<TavernCharacter> CopyAsync(
        TerminalActor actor, Guid source, CopyTavernCharacter command, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (command.Id == Guid.Empty || command.Id == source || command.SourceVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_COPY_INVALID");
        var original = await FindCardAsync(actor.Subject, source, includeImage: true, token);
        if (original.Character.Version != command.SourceVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        var result = await repository.CreateAsync(actor, command.Id, original.Character.Draft with { Name = Name(command.Name) },
            clock.GetUtcNow(), "tavern.character.copy", token,
            new(original.SourceJson, original.Image, original.AssetArchive, ReplaceImage: true), original.Character.Organization,
            original.CopySource, current => RequireAccessAsync(actor, current));
        await RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernCardImportResult> ImportAsync(
        TerminalActor actor, Guid id, long expectedVersion, JsonElement card, bool preview, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        return await PrepareImportAsync(actor, id, expectedVersion, card, new TavernCardAssets(), preview, token);
    }

    public async Task<TavernCardImportResult> ImportLinkAsync(TerminalActor actor, Guid id, long expectedVersion,
        ImportTavernCharacterLink command, ITavernCardLinkSource source, bool preview, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        ValidateImport(id, expectedVersion);
        if (expectedVersion > 0 && (await FindAsync(actor.Subject, id, token)).Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");

        var download = await source.DownloadAsync(command.Url, token);
        var bytes = download.Card;
        await RequireTransferAsync(actor, token);
        if (TavernPngCard.HasSignature(bytes))
            return await PreparePngAsync(actor, id, expectedVersion, bytes, preview, token);
        if (TavernCharxCard.HasSignature(bytes))
            return await PrepareCharxAsync(actor, id, expectedVersion, bytes, preview, token);

        if (bytes.Length is 0 or > TavernCharacterCard.MaximumBytes)
            throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID");
        try
        {
            var utf8 = bytes.AsMemory();
            if (utf8.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
            using var json = JsonDocument.Parse(utf8);
            var portrait = download.Portrait is not null ? TavernPngCard.ReadImage(download.Portrait, token) : null;
            return await PrepareImportAsync(actor, id, expectedVersion, json.RootElement, new TavernCardAssets(), preview, token, portrait);
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID"); }
    }

    public async Task<TavernCardImportResult> ImportPngAsync(TerminalActor actor, Guid id, long expectedVersion,
        Stream input, bool preview, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        return await PreparePngAsync(actor, id, expectedVersion, await ReadUploadAsync(input, TavernPngCard.MaximumBytes, token), preview, token);
    }

    public async Task<TavernCardImportResult> ImportCharxAsync(TerminalActor actor, Guid id, long expectedVersion,
        Stream input, bool preview, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        return await PrepareCharxAsync(actor, id, expectedVersion, await ReadUploadAsync(input, TavernCharxCard.MaximumBytes, token), preview, token);
    }

    private static async Task<byte[]> ReadUploadAsync(Stream input, int limit, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var block = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(block, token)) != 0)
        {
            if (buffer.Length + read > limit)
                throw new ArgumentException("TAVERN_CHARACTER_CARD_TOO_LARGE");
            buffer.Write(block, 0, read);
        }
        return buffer.ToArray();
    }

    private async Task<TavernCardImportResult> PreparePngAsync(TerminalActor actor, Guid id, long expectedVersion,
        ReadOnlyMemory<byte> bytes, bool preview, CancellationToken token)
    {
        var file = TavernPngCard.Read(bytes.Span, token);
        try
        {
            using var json = JsonDocument.Parse(file.Metadata);
            // Some community exports carry V3 data under the legacy chara keyword.
            return await PrepareImportAsync(actor, id, expectedVersion, json.RootElement, file.Assets,
                preview, token, file.Image, requiredVersion3: file.UsesV3Keyword);
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID"); }
    }

    private async Task<TavernCardImportResult> PrepareCharxAsync(TerminalActor actor, Guid id, long expectedVersion,
        byte[] bytes, bool preview, CancellationToken token)
    {
        var file = TavernCharxCard.Read(bytes, requireCard: true, token);
        try
        {
            var utf8 = file.Json!.AsMemory();
            if (utf8.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
            using var json = JsonDocument.Parse(utf8);
            return await PrepareImportAsync(actor, id, expectedVersion, json.RootElement, file.Assets,
                preview, token, requiredVersion3: true, fromCharx: true);
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID"); }
    }

    public async Task<byte[]> ExportAsync(TerminalActor actor, Guid id, CancellationToken token, long? expectedVersion = null)
    {
        await RequireTransferAsync(actor, token);
        var stored = await FindCardAsync(actor.Subject, id, includeImage: false, token);
        if (expectedVersion is { } version && version != stored.Character.Version)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        var json = TavernCharacterBook.Apply(TavernCharacterCard.Write(stored.Character.Draft, stored.SourceJson), stored.PrimaryWorldBook, stored.WorldBookBindingKnown);
        var result = stored.AssetArchive is null ? json : ReadAssets(stored, token).Reformat(json, TavernAssetFormat.Json);
        await RequireTransferAsync(actor, token);
        return result;
    }

    public async Task<byte[]> ExportPngAsync(TerminalActor actor, Guid id, CancellationToken token, long? expectedVersion = null)
    {
        await RequireTransferAsync(actor, token);
        var stored = await FindCardAsync(actor.Subject, id, includeImage: true, token);
        if (expectedVersion is { } version && version != stored.Character.Version)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        var json = TavernCharacterCard.Write(stored.Character.Draft, stored.SourceJson, out var version3);
        json = TavernCharacterBook.Apply(json, stored.PrimaryWorldBook, stored.WorldBookBindingKnown);
        var assets = stored.AssetArchive is null ? null : ReadAssets(stored, token);
        var result = assets is null ? TavernPngCard.Write(stored.Image, json, version3) :
            TavernPngCard.Write(stored.Image, assets.Reformat(json, TavernAssetFormat.Png), version3, assets);
        await RequireTransferAsync(actor, token);
        return result;
    }

    public async Task<byte[]> ExportCharxAsync(TerminalActor actor, Guid id, CancellationToken token, long? expectedVersion = null)
    {
        await RequireTransferAsync(actor, token);
        var stored = await FindCardAsync(actor.Subject, id, includeImage: true, token);
        if (expectedVersion is { } version && version != stored.Character.Version)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        var json = TavernCharacterCard.Write(stored.Character.Draft, stored.SourceJson, out _, forceV3: true);
        json = TavernCharacterBook.Apply(json, stored.PrimaryWorldBook, stored.WorldBookBindingKnown);
        var assets = ReadAssets(stored, token);
        var result = TavernCharxCard.Write(assets, assets.Reformat(json, TavernAssetFormat.Charx, stored.Image));
        await RequireTransferAsync(actor, token);
        return result;
    }

    private static TavernCardAssets ReadAssets(TavernStoredCard stored, CancellationToken token) =>
        stored.AssetArchive is null ? new() : TavernCharxCard.Read(stored.AssetArchive, requireCard: false, token).Assets;

    private async Task<TavernCardImportResult> PrepareImportAsync(TerminalActor actor, Guid id, long expectedVersion,
        JsonElement input, TavernCardAssets assets, bool preview, CancellationToken token, byte[]? image = null,
        bool requiredVersion3 = false, bool fromCharx = false)
    {
        ValidateImport(id, expectedVersion);
        var parsed = TavernCharacterCard.Read(input, assets);
        if (!parsed.Version3 && (requiredVersion3 || assets.Files.Count != 0))
            throw new ArgumentException("TAVERN_CHARACTER_CARD_VERSION_MISMATCH");
        if (image is null && parsed.Version3 && assets.Files.Count > 0)
            image = assets.CoverFromIcon(JsonNode.Parse(parsed.SourceJson)!["data"]!.AsObject(), token);
        var draft = Normalize(parsed.Draft);
        var card = new TavernCardContent(parsed.SourceJson, image,
            assets.Files.Count == 0 ? null : TavernCharxCard.Write(assets), fromCharx || image is not null);
        var prepared = new PreparedTavernCard(id, expectedVersion, draft, card, preview
            ? EligibleLibraryTags(parsed.Draft.Metadata?.EmbeddedTags ?? []).ToArray() : []);
        await RequireTransferAsync(actor, token);
        if (!preview)
            return new(await SavePreparedImportAsync(actor, prepared, null, token), null);

        if (expectedVersion > 0 && (await FindAsync(actor.Subject, id, token)).Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        TavernPreviewTag[] tags = [];
        if (prepared.EligibleTags.Length > 0)
        {
            var existing = await repository.ReadExistingTagsAsync(actor.Subject, token);
            tags = prepared.EligibleTags.Select(tag => new TavernPreviewTag(tag, existing.ContainsKey(tag))).ToArray();
        }
        await RequireTransferAsync(actor, token);
        var staged = previews.Add(actor, prepared);
        return new(null, new(staged.Id, draft.Name!, staged.Expires, expectedVersion > 0, tags));
    }

    public async Task<TavernCharacter> ConfirmImportAsync(TerminalActor actor, Guid id, Guid previewId,
        ConfirmTavernCardImport command, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        var prepared = previews.Read(actor, id, previewId);
        if (command.Tags is null) throw new ArgumentException("TAVERN_CHARACTER_PREVIEW_TAGS_INVALID");
        var selected = NormalizeTags(command.Tags);
        var allowed = prepared.EligibleTags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Any(tag => !allowed.Contains(tag)))
            throw new ArgumentException("TAVERN_CHARACTER_PREVIEW_TAGS_INVALID");
        var saved = await SavePreparedImportAsync(actor, prepared, selected, token);
        previews.Remove(actor, id, previewId);
        return saved;
    }

    public async Task DiscardImportAsync(TerminalActor actor, Guid id, Guid previewId, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        previews.Remove(actor, id, previewId);
    }

    private async Task<TavernCharacter> SavePreparedImportAsync(TerminalActor actor, PreparedTavernCard prepared,
        string[]? selected, CancellationToken token)
    {
        var (id, expectedVersion, draft, card, eligible) = prepared;
        TavernCharacterOrganization? organization = null;
        if (selected is { Length: > 0 })
        {
            var current = expectedVersion > 0 ? await FindAsync(actor.Subject, id, token) : null;
            if (current is not null && current.Version != expectedVersion)
                throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
            var comparer = StringComparer.OrdinalIgnoreCase;
            var selection = selected.ToHashSet(comparer);
            var names = await repository.ReadExistingTagsAsync(actor.Subject, token);
            var additions = eligible.Where(selection.Contains).Select(tag => names.GetValueOrDefault(tag, tag));
            var tags = (current?.Organization.Tags ?? []).Union(additions, comparer).ToArray();
            if (tags.Length > MaximumTags) throw new ArgumentException("TAVERN_CHARACTER_TAGS_INVALID");
            organization = new(current?.Organization.Favorite ?? false, tags);
        }
        if (selected is not null) await RequireTransferAsync(actor, token);
        var now = clock.GetUtcNow();
        var result = expectedVersion == 0
            ? await repository.CreateAsync(actor, id, draft, now, "tavern.character.import", token, card, organization, authorize: current => RequireTransferAsync(actor, current))
            : await repository.UpdateAsync(actor, id, expectedVersion, draft, now, token, card, organization, current => RequireTransferAsync(actor, current));
        await RequireTransferAsync(actor, token); return result;
    }

    private static void ValidateImport(Guid id, long expectedVersion)
    {
        if (id == Guid.Empty || expectedVersion < 0)
            throw new ArgumentException("TAVERN_CHARACTER_IMPORT_INVALID");
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (expectedVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_DELETE_INVALID");
        await repository.DeleteAsync(actor, id, expectedVersion, clock.GetUtcNow(), token);
    }

    internal async Task RequireAccessAsync(TerminalActor actor, CancellationToken token)
    {
        if (!await CanUseAsync(actor, token))
            throw new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED");
    }

    private async Task<TavernCharacter> FindAsync(string owner, Guid id, CancellationToken token) =>
        await repository.FindAsync(owner, id, token) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");

    private async Task<TavernStoredCard> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token) =>
        await repository.FindCardAsync(owner, id, includeImage, token) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");

    private async Task RequireTransferAsync(TerminalActor actor, CancellationToken token)
    {
        if (!(await AccessAsync(actor, token)).CanTransfer)
            throw new UnauthorizedAccessException("TAVERN_TRANSFER_NOT_GRANTED");
    }

    private static TavernCharacterDraft Normalize(TavernCharacterDraft draft)
    {
        var alternate = draft.AlternateGreetings ?? [];
        if (alternate.Length > 16)
            throw new ArgumentException("TAVERN_CHARACTER_ALTERNATES_INVALID");
        return new(Name(draft.Name), Text(draft.Description, 16000, true), Text(draft.Personality, 8000, true),
            Text(draft.Scenario, 8000, true), Text(draft.Greeting, 8000, true),
            [.. alternate.Select(value => Text(value, 8000, true))], Text(draft.ExampleDialogue, 16000, true));
    }

    private static TavernCardMetadata? NormalizeMetadata(TavernCardMetadata? metadata)
    {
        if (metadata is null) return null;
        if (metadata.SystemPrompt is { } main) TavernPromptOverride.Validate(main);
        if (metadata.PostHistoryInstructions is { } post) TavernPromptOverride.Validate(post);
        return new(metadata.Creator is null ? null : Text(metadata.Creator, 512),
            metadata.CharacterVersion is null ? null : Text(metadata.CharacterVersion, 128),
            metadata.CreatorNotes is null ? null : Text(metadata.CreatorNotes, 32000, true),
            metadata.EmbeddedTags is null ? null : NormalizeTags(metadata.EmbeddedTags),
            metadata.SystemPrompt is null ? null : Text(metadata.SystemPrompt, 16000, true),
            metadata.PostHistoryInstructions is null ? null : Text(metadata.PostHistoryInstructions, 16000, true));
    }

    private static string[] NormalizeTags(string[]? values)
    {
        if (values is null) return [];
        if (values.Length > MaximumTags) throw new ArgumentException("TAVERN_CHARACTER_TAGS_INVALID");
        var tags = values.Select(value => value?.Trim() ?? "").ToArray();
        if (tags.Any(tag => !IsLibraryTag(tag)) ||
            tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Length)
            throw new ArgumentException("TAVERN_CHARACTER_TAGS_INVALID");
        return tags;
    }

    public static bool IsLibraryTag(string tag) => tag.Length is >= 1 and <= 80 && !tag.Any(char.IsControl);
    public static IEnumerable<string> EligibleLibraryTags(IEnumerable<string> tags) =>
        tags.Select(tag => tag.Trim()).Where(IsLibraryTag).Distinct(StringComparer.OrdinalIgnoreCase);

    private static string Name(string? value)
    {
        var name = Text(value?.Trim(), 120);
        return name.Length > 0 ? name : throw new ArgumentException("TAVERN_CHARACTER_NAME_REQUIRED");
    }

    private static string Text(string? value, int maxLength, bool multiline = false)
    {
        value ??= "";
        if (value.Length > maxLength || value.Any(character => char.IsControl(character) &&
            !(multiline && character is '\n' or '\r' or '\t')))
            throw new ArgumentException("TAVERN_CHARACTER_TEXT_INVALID");
        return value;
    }
}
