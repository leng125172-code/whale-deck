using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernLibraryTagStyle(string Name, string? Background, string? TextColor, string Folder);
public sealed record TavernLibraryLayout([property: JsonRequired] long Version, [property: JsonRequired] bool FoldersEnabled,
    [property: JsonRequired] TavernLibraryTagStyle[] Tags);
public sealed record TavernLibraryAssignment([property: JsonRequired] Guid Id, [property: JsonRequired] bool Favorite,
    [property: JsonRequired] string[] Tags);
public sealed record TavernLibraryBackup([property: JsonRequired] int FormatVersion, [property: JsonRequired] bool FoldersEnabled,
    [property: JsonRequired] TavernLibraryTagStyle[] Tags, [property: JsonRequired] TavernLibraryAssignment[] Characters);
public sealed record RestoreTavernLibrary([property: JsonRequired] long ExpectedVersion, [property: JsonRequired] TavernLibraryBackup Backup,
    TavernCharacterReference? OpenCharacter);
public sealed record TavernLibraryRestoreResult(int Updated, int Skipped, TavernLibraryLayout Layout, TavernCharacterSummary? UpdatedCharacter);

public sealed partial class TavernCharacters
{
    public const int MaximumLibraryStyles = 512;
    public const int MaximumLibraryBackupCharacters = 10000;
    public const int MaximumLibraryBackupBytes = 7 * 1024 * 1024;
    private static readonly JsonSerializerOptions LibraryJson = new(JsonSerializerDefaults.Web);

    public async Task<TavernLibraryLayout> ReadLayoutAsync(TerminalActor actor, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await repository.ReadLayoutAsync(actor.Subject, token);
    }

    public async Task<TavernLibraryLayout> SaveLayoutAsync(TerminalActor actor, TavernLibraryLayout layout, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (layout.Version < 0) throw new ArgumentException("TAVERN_LIBRARY_LAYOUT_INVALID");
        return await repository.SaveLayoutAsync(actor, layout with { Tags = NormalizeStyles(layout.Tags) }, clock.GetUtcNow(), token);
    }

    public async Task<byte[]> ExportLibraryAsync(TerminalActor actor, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        var backup = await repository.ReadLibraryBackupAsync(actor.Subject, token);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(backup, LibraryJson);
        if (bytes.Length > MaximumLibraryBackupBytes) throw new ArgumentException("TAVERN_LIBRARY_BACKUP_LIMIT");
        return bytes;
    }

    public async Task<TavernLibraryRestoreResult> RestoreLibraryAsync(TerminalActor actor, RestoreTavernLibrary command,
        CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        if (command.ExpectedVersion < 0 || command.Backup is not { FormatVersion: 1 } backup ||
            backup.Characters is not { Length: <= MaximumLibraryBackupCharacters } characters ||
            characters.Any(row => row is null || row.Id == Guid.Empty || row.Tags is null) ||
            characters.Select(row => row.Id).Distinct().Count() != characters.Length ||
            command.OpenCharacter is { } open && (open.Id == Guid.Empty || open.ExpectedVersion < 1))
            throw new ArgumentException("TAVERN_LIBRARY_BACKUP_INVALID");

        return await repository.RestoreLibraryAsync(actor, command with
        {
            Backup = backup with
            {
                Tags = NormalizeStyles(backup.Tags),
                Characters = characters.Select(row => row with { Tags = NormalizeTags(row.Tags) }).ToArray()
            }
        }, clock.GetUtcNow(), token);
    }

    private static TavernLibraryTagStyle[] NormalizeStyles(TavernLibraryTagStyle[]? tags)
    {
        if (tags is null || tags.Length > MaximumLibraryStyles || tags.Any(tag => tag is null))
            throw new ArgumentException("TAVERN_LIBRARY_LAYOUT_INVALID");
        var result = tags.Select(tag =>
        {
            if (tag.Folder is not ("none" or "open" or "closed"))
                throw new ArgumentException("TAVERN_LIBRARY_LAYOUT_INVALID");
            return new TavernLibraryTagStyle(NormalizeTags([tag.Name ?? ""])[0],
                NormalizeColor(tag.Background), NormalizeColor(tag.TextColor), tag.Folder);
        }).ToArray();
        if (result.Select(tag => tag.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length)
            throw new ArgumentException("TAVERN_LIBRARY_LAYOUT_INVALID");
        return result;
    }

    private static string? NormalizeColor(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length != 7 || value[0] != '#' || value.Skip(1).Any(c => !char.IsAsciiHexDigit(c)))
            throw new ArgumentException("TAVERN_LIBRARY_LAYOUT_INVALID");
        return value.ToUpperInvariant();
    }
}
