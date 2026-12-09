using Microsoft.EntityFrameworkCore;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernWorldTagReferenceRecord> TavernWorldTagReferences => Set<TavernWorldTagReferenceRecord>();

    private static void ConfigureTavernWorldFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernWorldTagReferenceRecord>(entity =>
        {
            entity.ToTable("tavern_world_tag_references", table =>
            {
                table.HasCheckConstraint("ck_tavern_world_tag_references_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_world_tag_references_name", "NOT active OR (name <> '' AND name_key <> '')");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Name).HasMaxLength(80);
            entity.Property(row => row.NameKey).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            // Merged names deliberately keep multiple stable IDs; references to either remain valid.
            entity.HasIndex(row => new { row.OwnerSubject, row.NameKey, row.Active });
        });
    }
}

internal sealed class TavernWorldTagReferenceRecord
{
    public required string OwnerSubject { get; init; }
    public Guid Id { get; init; }
    public required string Name { get; set; }
    public required string NameKey { get; set; }
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
