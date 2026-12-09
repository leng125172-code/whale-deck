using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernWorldBookRecord> TavernWorldBooks => Set<TavernWorldBookRecord>();
    internal DbSet<TavernWorldBookBudgetRecord> TavernWorldBookBudgets => Set<TavernWorldBookBudgetRecord>();

    private static void ConfigureTavernWorldBooks(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernWorldBookBudgetRecord>(entity =>
        {
            entity.ToTable("tavern_worldbook_budgets");
            entity.HasKey(row => row.OwnerSubject);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
        });
        modelBuilder.Entity<TavernWorldBookRecord>(entity =>
        {
            entity.ToTable("tavern_worldbooks", table =>
            {
                table.HasCheckConstraint("ck_tavern_worldbooks_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_worldbooks_entries", "entry_count BETWEEN 0 AND 2048");
                table.HasCheckConstraint("ck_tavern_worldbooks_deleted", "NOT deleted OR (name = '' AND entry_count = 0 AND draft_json = '{}'::jsonb)");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.Deleted, row.Name, row.Id });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.Name).HasMaxLength(120);
            entity.Property(row => row.DraftJson).HasColumnType("jsonb");
            entity.HasOne<TavernWorldBookBudgetRecord>().WithMany().HasForeignKey(row => row.OwnerSubject).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

internal sealed class TavernWorldBookBudgetRecord
{
    public required string OwnerSubject { get; init; }
}

internal sealed class TavernWorldBookRecord
{
    public required string OwnerSubject { get; init; }
    public Guid Id { get; init; }
    public long Version { get; set; }
    public bool Deleted { get; set; }
    public string Name { get; set; } = "";
    public int EntryCount { get; set; }
    public required string DraftJson { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    internal TavernWorldBook View() => new(Id, Version, JsonSerializer.Deserialize<TavernWorldBookDraft>(DraftJson)!, UpdatedAtUtc);
}
