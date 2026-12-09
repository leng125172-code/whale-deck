using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernConversationRecord> TavernConversations => Set<TavernConversationRecord>();
    internal DbSet<TavernMessageRecord> TavernMessages => Set<TavernMessageRecord>();

    private static void ConfigureTavernConversations(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernConversationRecord>(entity =>
        {
            entity.ToTable("tavern_conversations", table =>
            {
                table.HasCheckConstraint("ck_tavern_conversations_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_conversations_title",
                    "(deleted AND title = '' AND character_name = '') OR (NOT deleted AND title <> '')");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.Deleted, row.UpdatedAtUtc, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.CharacterId, row.Deleted, row.LastActivityAtUtc });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Title).HasMaxLength(Application.Services.TavernConversations.TitleLimit);
            entity.Property(row => row.CharacterName).HasMaxLength(120);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<TavernCharacterRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CharacterId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TavernMessageRecord>(entity =>
        {
            entity.ToTable("tavern_messages", table =>
            {
                table.HasCheckConstraint("ck_tavern_messages_position", "position > 0");
                table.HasCheckConstraint("ck_tavern_messages_speaker", "speaker IN ('user','character')");
                table.HasCheckConstraint("ck_tavern_messages_text", "(deleted AND text = '') OR (NOT deleted AND text <> '')");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.ConversationId, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.ConversationId, row.Deleted, row.Position });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Speaker).HasMaxLength(12);
            entity.Property(row => row.Text).HasMaxLength(Application.Services.TavernConversations.MessageLimit);
            entity.HasOne<TavernConversationRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ConversationId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernConversationRecord
{
    public required string OwnerSubject { get; init; }
    public Guid Id { get; init; }
    public Guid CharacterId { get; init; }
    public required string CharacterName { get; set; }
    public required string Title { get; set; }
    public long Version { get; set; } = 1;
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset LastActivityAtUtc { get; set; }

    internal TavernConversation View() => new(Id, CharacterId, CharacterName, Title, Version, CreatedAtUtc, UpdatedAtUtc);
}

internal sealed class TavernMessageRecord
{
    public required string OwnerSubject { get; init; }
    public Guid ConversationId { get; init; }
    public Guid Id { get; init; }
    public long Position { get; set; }
    public required string Speaker { get; init; }
    public Guid? CopiedFromId { get; init; }
    public required string Text { get; set; }
    public bool Excluded { get; set; }
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    internal TavernChatMessage View() => new(Id, Position, Speaker, Text, Excluded, CreatedAtUtc, UpdatedAtUtc);
}
