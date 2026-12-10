using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernAuthorNoteSettingsRecord> TavernAuthorNoteSettings => Set<TavernAuthorNoteSettingsRecord>();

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
