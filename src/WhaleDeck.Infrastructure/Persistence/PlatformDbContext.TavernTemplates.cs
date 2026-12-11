using Microsoft.EntityFrameworkCore;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernTemplateSettingsRecord> TavernTemplateSettings => Set<TavernTemplateSettingsRecord>();
    private static void ConfigureTavernTemplates(ModelBuilder builder)
    {
        builder.Entity<TavernTemplateSettingsRecord>(entity =>
        {
            entity.ToTable("tavern_template_settings", table =>
            {
                table.HasCheckConstraint("ck_tavern_template_settings_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_template_settings_bytes", "octet_length(settings_json::text) <= 2097152");
            });
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.SettingsJson).HasColumnType("jsonb");
        });
    }
}
internal sealed class TavernTemplateSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string SettingsJson { get; set; }
}
