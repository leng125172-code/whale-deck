using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernPersonaSettingsRecord> TavernPersonaSettings => Set<TavernPersonaSettingsRecord>();

    private static void ConfigureTavernPersonas(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernPersonaSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_persona_settings", table =>
                table.HasCheckConstraint("ck_tavern_persona_settings_version", "version > 0"));
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.SettingsJson).HasColumnType("jsonb");
        });
    }
}

internal sealed class TavernPersonaSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string SettingsJson { get; set; }
    internal TavernPersonaSettings View() => new(Version, JsonSerializer.Deserialize<TavernPersonaDraft>(SettingsJson)!);
}
