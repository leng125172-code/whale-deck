using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernPromptSettingsRecord> TavernPromptSettings => Set<TavernPromptSettingsRecord>();

    private static void ConfigureTavernPrompts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernPromptSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_prompt_settings", table =>
                table.HasCheckConstraint("ck_tavern_prompt_settings_version", "version > 0"));
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.SettingsJson).HasColumnType("jsonb");
        });
    }
}

internal sealed class TavernPromptSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string SettingsJson { get; set; }
    internal TavernPromptSettings View() => new(Version, JsonSerializer.Deserialize<TavernPromptDraft>(SettingsJson)!);
}
