using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<TavernCharacterRecord> TavernCharacters => Set<TavernCharacterRecord>();
    internal DbSet<TavernLibraryLayoutRecord> TavernLibraryLayouts => Set<TavernLibraryLayoutRecord>();

    private static void ConfigureTavernCharacters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TavernLibraryLayoutRecord>(entity =>
        {
            entity.ToTable("tavern_library_layouts", table =>
                table.HasCheckConstraint("ck_tavern_library_layouts_version", "version > 0"));
            entity.HasKey(item => item.OwnerSubject);
            entity.Property(item => item.OwnerSubject).HasMaxLength(256);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.Property(item => item.TagsJson).HasColumnType("jsonb");
        });
        modelBuilder.Entity<TavernCharacterRecord>(entity =>
        {
            entity.ToTable("tavern_characters", table =>
            {
                table.HasCheckConstraint("ck_tavern_characters_version", "version > 0");
                table.HasCheckConstraint("ck_tavern_characters_token_counts",
                    "(cl100k_tokens IS NULL AND o200k_tokens IS NULL) OR " +
                    "(cl100k_tokens IS NOT NULL AND o200k_tokens IS NOT NULL AND cl100k_tokens >= 0 AND o200k_tokens >= 0)");
            });
            entity.HasKey(item => new { item.OwnerSubject, item.Id });
            entity.HasIndex(item => new { item.OwnerSubject, item.Deleted, item.Name, item.Id });
            entity.HasIndex(item => new { item.OwnerSubject, item.Deleted, item.CreatedAtUtc, item.Id });
            entity.HasIndex(item => new { item.OwnerSubject, item.Deleted, item.Cl100kTokens, item.Id });
            entity.HasIndex(item => new { item.OwnerSubject, item.Deleted, item.O200kTokens, item.Id });
            entity.Property(item => item.OwnerSubject).HasMaxLength(256);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.Property(item => item.Name).HasMaxLength(120);
            entity.Property(item => item.Description).HasMaxLength(16000);
            entity.Property(item => item.Personality).HasMaxLength(8000);
            entity.Property(item => item.Scenario).HasMaxLength(8000);
            entity.Property(item => item.Greeting).HasMaxLength(8000);
            entity.Property(item => item.ExampleDialogue).HasMaxLength(16000);
        });
        modelBuilder.Entity<TavernCharacterImageRecord>(entity =>
        {
            entity.ToTable("tavern_character_images");
            entity.HasKey(item => new { item.OwnerSubject, item.CharacterId });
            entity.Property(item => item.OwnerSubject).HasMaxLength(256);
            entity.HasOne<TavernCharacterRecord>().WithOne(row => row.CardImage)
                .HasForeignKey<TavernCharacterImageRecord>(item => new { item.OwnerSubject, item.CharacterId })
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TavernCharacterAssetRecord>(entity =>
        {
            entity.ToTable("tavern_character_assets", table =>
                table.HasCheckConstraint("ck_tavern_character_assets_size", "octet_length(archive) BETWEEN 1 AND 25165824"));
            entity.HasKey(item => new { item.OwnerSubject, item.CharacterId });
            entity.Property(item => item.OwnerSubject).HasMaxLength(256);
            entity.HasOne<TavernCharacterRecord>().WithOne(row => row.CardAssets)
                .HasForeignKey<TavernCharacterAssetRecord>(item => new { item.OwnerSubject, item.CharacterId })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class TavernLibraryLayoutRecord
{
    public required string OwnerSubject { get; init; }
    public long Version { get; set; }
    public bool FoldersEnabled { get; set; }
    public string TagsJson { get; set; } = "[]";
}

internal sealed class TavernCharacterRecord
{
    internal static TavernCharacterDraft Empty { get; } = new("", "", "", "", "", [], "");
    public required string OwnerSubject { get; init; }
    public Guid Id { get; init; }
    public long Version { get; set; } = 1;
    public bool Deleted { get; set; }
    public bool Favorite { get; set; }
    public string[] LibraryTags { get; set; } = [];
    public int? Cl100kTokens { get; set; }
    public int? O200kTokens { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Personality { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string Greeting { get; set; } = "";
    public string[] AlternateGreetings { get; set; } = [];
    public string ExampleDialogue { get; set; } = "";
    public string? SourceCardJson { get; set; }
    public TavernCharacterImageRecord? CardImage { get; set; }
    public TavernCharacterAssetRecord? CardAssets { get; set; }

    internal void SetDraft(TavernCharacterDraft draft, DateTimeOffset now)
    {
        Name = draft.Name!;
        Description = draft.Description!;
        Personality = draft.Personality!;
        Scenario = draft.Scenario!;
        Greeting = draft.Greeting!;
        AlternateGreetings = draft.AlternateGreetings!.ToArray();
        ExampleDialogue = draft.ExampleDialogue!;
        UpdatedAtUtc = now;
    }

    internal TavernCharacter View() => new(Id, Version,
        new(Name, Description, Personality, Scenario, Greeting, AlternateGreetings.ToArray(), ExampleDialogue,
            TavernCharacterCard.ReadMetadata(SourceCardJson)), UpdatedAtUtc, new(Favorite, LibraryTags.ToArray()));
}

internal sealed class TavernCharacterImageRecord
{
    public required string OwnerSubject { get; init; }
    public Guid CharacterId { get; init; }
    public required byte[] Bytes { get; set; }
}

internal sealed class TavernCharacterAssetRecord
{
    public required string OwnerSubject { get; init; }
    public Guid CharacterId { get; init; }
    public required byte[] Archive { get; set; }
}
