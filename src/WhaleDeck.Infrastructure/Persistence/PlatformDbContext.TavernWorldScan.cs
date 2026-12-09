using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernWorldScanSettingsRecord> TavernWorldScanSettings => Set<TavernWorldScanSettingsRecord>();

    private static void ConfigureTavernWorldScan(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernWorldScanSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_world_scan_settings", table =>
                table.HasCheckConstraint("ck_tavern_world_scan_settings_version", "version > 0"));
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.SettingsJson).HasColumnType("jsonb");
        });
    }
}

internal sealed class TavernWorldScanSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string SettingsJson { get; set; }
    internal TavernWorldScanSettings View() => new(Version, JsonSerializer.Deserialize<TavernWorldScanDraft>(SettingsJson)!);
}
