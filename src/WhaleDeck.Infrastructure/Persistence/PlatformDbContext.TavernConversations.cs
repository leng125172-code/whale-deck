using System.Text.Json;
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
                table.HasCheckConstraint("ck_tavern_conversations_macro_origin", "macro_origin_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("ck_tavern_conversations_persona", "persona_id IS NULL OR persona_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                table.HasCheckConstraint("ck_tavern_conversations_title",
                    "(deleted AND title = '' AND character_name = '') OR (NOT deleted AND title <> '')");
                table.HasCheckConstraint("ck_tavern_conversations_origin",
                    "(parent_id IS NULL AND parent_message_id IS NULL AND parent_version IS NULL AND branch_kind IS NULL) OR " +
                    "(parent_id IS NOT NULL AND parent_id <> id AND parent_message_id IS NOT NULL AND " +
                    "parent_version IS NOT NULL AND parent_version > 0 AND branch_kind IS NOT NULL " +
                    "AND branch_kind IN ('branch', 'checkpoint'))");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.Deleted, row.UpdatedAtUtc, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.PersonaId });
            entity.HasIndex(row => new { row.OwnerSubject, row.CharacterId, row.Deleted, row.LastActivityAtUtc });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Title).HasMaxLength(Application.Services.TavernConversations.TitleLimit);
            entity.Property(row => row.CharacterName).HasMaxLength(120);
            entity.Property(row => row.BranchKind).HasMaxLength(10);
            entity.Property(row => row.HeaderJson).HasColumnType("jsonb");
            entity.Property(row => row.ImportDigest).HasMaxLength(64);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<TavernCharacterRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CharacterId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<TavernConversationRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ParentId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TavernMessageRecord>(entity =>
        {
            entity.ToTable("tavern_messages", table =>
            {
                table.HasCheckConstraint("ck_tavern_messages_position", "position > 0");
                table.HasCheckConstraint("ck_tavern_messages_speaker", "speaker IN ('user','character')");
                table.HasCheckConstraint("ck_tavern_messages_text", "NOT deleted OR text = ''");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.ConversationId, row.Id });
            entity.HasIndex(row => new { row.OwnerSubject, row.ConversationId, row.Deleted, row.Position });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Speaker).HasMaxLength(12);
            entity.Property(row => row.Text).HasMaxLength(Application.Services.TavernConversations.MessageLimit);
            entity.Property(row => row.SourceJson).HasColumnType("jsonb");
            entity.Property(row => row.IdentityJson).HasColumnType("jsonb");
            entity.HasOne<TavernConversationRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ConversationId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernConversationRecord
{
    public required string OwnerSubject { get; init; }
    public Guid Id { get; init; }
    public Guid MacroOriginId { get; init; }
    public Guid CharacterId { get; init; }
    public Guid? PersonaId { get; set; }
    public Guid? ParentId { get; init; }
    public Guid? ParentMessageId { get; init; }
    public long? ParentVersion { get; init; }
    public string? BranchKind { get; init; }
    public string? HeaderJson { get; set; }
    public string? ImportDigest { get; init; }
    public required string CharacterName { get; set; }
    public required string Title { get; set; }
    public long Version { get; set; } = 1;
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset LastActivityAtUtc { get; set; }

    internal TavernConversationOrigin? Origin() => ParentId is { } parent && ParentMessageId is { } message && BranchKind is { } kind
        ? new(parent, message, kind) : null;

    internal TavernConversation View() => new(Id, CharacterId, CharacterName, Title, Version, CreatedAtUtc, UpdatedAtUtc, Origin(), PersonaId);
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
    public string? SourceJson { get; set; }
    public string? IdentityJson { get; set; }
    internal TavernPersonaIdentity? Identity() => IdentityJson is null
        ? (Speaker == "user" ? TavernChatJsonl.ReadIdentity(SourceJson) : null)
        : JsonSerializer.Deserialize<TavernPersonaIdentity>(IdentityJson);
    public bool Excluded { get; set; }
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    internal TavernChatMessage View() => new(Id, Position, Speaker, Text, Excluded, CreatedAtUtc, UpdatedAtUtc,
        TavernChatSwipes.Describe(SourceJson, Speaker, Text), Identity());
}
