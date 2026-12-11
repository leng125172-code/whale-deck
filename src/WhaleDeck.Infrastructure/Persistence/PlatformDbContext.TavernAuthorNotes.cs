using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernAuthorNoteSettingsRecord> TavernAuthorNoteSettings => Set<TavernAuthorNoteSettingsRecord>();
    internal DbSet<TavernCharacterAuthorNoteRecord> TavernCharacterAuthorNotes => Set<TavernCharacterAuthorNoteRecord>();

    private static void ConfigureTavernAuthorNotes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernAuthorNoteSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_author_note_settings", table =>
                table.HasCheckConstraint("ck_tavern_author_note_settings_version", "version > 0"));
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.NoteJson).HasColumnType("jsonb");
        });
        modelBuilder.Entity<TavernCharacterAuthorNoteRecord>(entity =>
        {
            entity.ToTable("tavern_character_author_notes", table =>
            {
                table.HasCheckConstraint("ck_tavern_character_author_notes_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_character_author_notes_position", "position BETWEEN 0 AND 2");
                table.HasCheckConstraint("ck_tavern_character_author_notes_content", "octet_length(content) <= 65536");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.CharacterId });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<TavernCharacterRecord>().WithOne().HasForeignKey<TavernCharacterAuthorNoteRecord>(row =>
                new { row.OwnerSubject, row.CharacterId }).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernAuthorNoteSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string NoteJson { get; set; }
    public bool AllowWorldScan { get; set; }
    internal TavernAuthorNoteSettings View() => new(Version, JsonSerializer.Deserialize<TavernAuthorNoteDraft>(NoteJson)!, AllowWorldScan);
}

internal sealed class TavernCharacterAuthorNoteRecord
{
    public required string OwnerSubject { get; init; }
    public Guid CharacterId { get; init; }
    public long Version { get; set; }
    public string Content { get; set; } = "";
    public bool Enabled { get; set; }
    public int Position { get; set; }
    internal TavernCharacterAuthorNote Draft() => new(Content, Enabled, Position);
    internal TavernCharacterAuthorNoteSettings View(long characterVersion) => new(CharacterId, characterVersion, Version, Draft());
}
