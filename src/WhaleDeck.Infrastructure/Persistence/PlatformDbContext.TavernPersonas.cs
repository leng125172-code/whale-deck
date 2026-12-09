using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernPersonaSettingsRecord> TavernPersonaSettings => Set<TavernPersonaSettingsRecord>();
    internal DbSet<TavernPersonaAvatarRecord> TavernPersonaAvatars => Set<TavernPersonaAvatarRecord>();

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
        modelBuilder.Entity<TavernPersonaAvatarRecord>(entity =>
        {
            entity.ToTable("tavern_persona_avatars", table => table.HasCheckConstraint(
                "ck_tavern_persona_avatars_bytes", "octet_length(image) > 0 AND octet_length(image) <= 8388608"));
            entity.HasKey(row => new { row.OwnerSubject, row.PersonaId });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.HasOne<TavernPersonaSettingsRecord>().WithMany().HasForeignKey(row => row.OwnerSubject)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernPersonaSettingsRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public required string SettingsJson { get; set; }
    internal TavernPersonaSettings View() => new(Version, TavernPersonaBindings.Normalize(JsonSerializer.Deserialize<TavernPersonaDraft>(SettingsJson)!));
}

internal sealed class TavernPersonaAvatarRecord
{
    public required string OwnerSubject { get; init; }
    public Guid PersonaId { get; init; }
    public required byte[] Image { get; set; }
}
