using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernWorldBookBindingRecord> TavernWorldBookBindings => Set<TavernWorldBookBindingRecord>();

    private static void ConfigureTavernWorldBookBindings(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernWorldBookBindingRecord>(entity =>
        {
            entity.ToTable("tavern_worldbook_bindings", table =>
            {
                table.HasCheckConstraint("ck_tavern_worldbook_bindings_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_worldbook_bindings_primary", "primary_book_id IS NULL OR (scope = 'character' AND book_ids @> jsonb_build_array(primary_book_id::text))");
                table.HasCheckConstraint("ck_tavern_worldbook_bindings_scope",
                    "scope IN ('global','character','persona','chat') AND ((scope = 'global') = (target_id = '00000000-0000-0000-0000-000000000000'::uuid))");
                table.HasCheckConstraint("ck_tavern_worldbook_bindings_books",
                    "jsonb_typeof(book_ids) = 'array' AND jsonb_array_length(book_ids) <= CASE WHEN scope IN ('persona','chat') THEN 1 ELSE 64 END");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Scope, row.TargetId });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Scope).HasMaxLength(10);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.BookIds).HasColumnType("jsonb");
            entity.HasOne<TavernWorldBookBudgetRecord>().WithMany().HasForeignKey(row => row.OwnerSubject).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

internal sealed class TavernWorldBookBindingRecord
{
    public required string OwnerSubject { get; init; }
    public required string Scope { get; init; }
    public Guid TargetId { get; init; }
    public long Version { get; set; }
    public Guid? PrimaryBookId { get; set; }
    public string BookIds { get; set; } = "[]";
    internal Guid[] Ids() => JsonSerializer.Deserialize<Guid[]>(BookIds)!;
}
