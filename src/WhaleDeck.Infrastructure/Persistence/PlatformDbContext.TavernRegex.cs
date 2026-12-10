using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernRegexSettingsRecord> TavernRegexSettings => Set<TavernRegexSettingsRecord>();
    private static void ConfigureTavernRegex(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernRegexSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_regex_settings", table =>
            {
                table.HasCheckConstraint("ck_tavern_regex_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_regex_target", "target_id = coalesce(character_id, '00000000-0000-0000-0000-000000000000'::uuid) AND (character_id IS NULL OR character_id <> '00000000-0000-0000-0000-000000000000'::uuid)");
                table.HasCheckConstraint("ck_tavern_regex_scripts", "jsonb_typeof(scripts_json) = 'array' AND jsonb_array_length(scripts_json) <= 64 AND octet_length(scripts_json::text) <= 2500000");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.TargetId });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.ScriptsJson).HasColumnType("jsonb");
            entity.HasOne<TavernCharacterRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CharacterId })
                .HasPrincipalKey(row => new { row.OwnerSubject, row.Id }).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernRegexSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public Guid TargetId { get; init; }
    public Guid? CharacterId { get; init; }
    public long Version { get; set; }
    public bool Enabled { get; set; }
    public string ScriptsJson { get; set; } = "[]";
    internal TavernRegexSettings View() => new(TargetId, Version, Enabled, JsonSerializer.Deserialize<TavernRegexScript[]>(ScriptsJson)!);
}
