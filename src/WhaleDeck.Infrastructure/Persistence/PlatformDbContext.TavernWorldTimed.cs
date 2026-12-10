using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernWorldTimedRecord> TavernWorldTimedStates => Set<TavernWorldTimedRecord>();

    private static void ConfigureTavernWorldTimed(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernWorldTimedRecord>(entity =>
        {
            entity.ToTable("tavern_world_timed_states", table =>
            {
                table.HasCheckConstraint("ck_tavern_world_timed_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_world_timed_state",
                    "jsonb_typeof(state_json) = 'object' AND octet_length(state_json::text) <= 4194304");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.ConversationId });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.StateJson).HasColumnType("jsonb");
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<TavernConversationRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, Id = row.ConversationId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernWorldTimedRecord
{
    public required string OwnerSubject { get; init; }
    public Guid ConversationId { get; init; }
    public long Version { get; set; }
    public required string StateJson { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    internal TavernWorldTimedSnapshot View(CancellationToken token)
    {
        if (Version < 1 || StateJson.Length > TavernWorldTimedEffects.MaximumStateBytes) throw new InvalidOperationException("TAVERN_WORLD_TIMED_INVALID");
        var state = JsonSerializer.Deserialize<TavernWorldTimedState>(StateJson) ?? throw new InvalidOperationException("TAVERN_WORLD_TIMED_INVALID");
        TavernWorldTimedEffects.Validate(state, token);
        return new(Version, state);
    }
}
