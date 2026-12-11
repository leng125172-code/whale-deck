using Microsoft.EntityFrameworkCore;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    internal DbSet<AiRegistryRecord> AiRegistries => Set<AiRegistryRecord>();
    internal DbSet<AiProviderRecord> AiProviders => Set<AiProviderRecord>();
    internal DbSet<AiConnectionRecord> AiConnections => Set<AiConnectionRecord>();
    internal DbSet<AiModelRecord> AiModels => Set<AiModelRecord>();
    internal DbSet<AiPurposeRecord> AiPurposes => Set<AiPurposeRecord>();
    internal DbSet<AiCredentialRecord> AiCredentials => Set<AiCredentialRecord>();

    private static void ConfigureAiProviders(ModelBuilder builder)
    {
        builder.Entity<AiRegistryRecord>(entity =>
        {
            entity.ToTable("ai_provider_registries", table => table.HasCheckConstraint("ck_ai_registry_version", "version > 0"));
            entity.HasKey(row => row.OwnerSubject); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Version).IsConcurrencyToken();
        });
        builder.Entity<AiProviderRecord>(entity =>
        {
            entity.ToTable("ai_providers", table =>
            {
                table.HasCheckConstraint("ck_ai_provider_version", "version > 0");
                table.HasCheckConstraint("ck_ai_provider_payload", "octet_length(definition_json::text) <= 16384");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id }); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.DefinitionJson).HasColumnType("jsonb"); entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<AiRegistryRecord>().WithMany().HasForeignKey(row => row.OwnerSubject).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AiConnectionRecord>(entity =>
        {
            entity.ToTable("ai_provider_connections", table =>
            {
                table.HasCheckConstraint("ck_ai_connection_version", "version > 0");
                table.HasCheckConstraint("ck_ai_connection_payload", "octet_length(definition_json::text) <= 16384");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id }); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.DefinitionJson).HasColumnType("jsonb"); entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<AiProviderRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ProviderId }).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AiModelRecord>(entity =>
        {
            entity.ToTable("ai_provider_models", table =>
            {
                table.HasCheckConstraint("ck_ai_model_version", "version > 0");
                table.HasCheckConstraint("ck_ai_model_payload", "octet_length(definition_json::text) <= 16384");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id }); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.DefinitionJson).HasColumnType("jsonb"); entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<AiConnectionRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ConnectionId }).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AiPurposeRecord>(entity =>
        {
            entity.ToTable("ai_provider_purposes", table =>
            {
                table.HasCheckConstraint("ck_ai_purpose_version", "version > 0");
                table.HasCheckConstraint("ck_ai_purpose_payload", "octet_length(definition_json::text) <= 4096");
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Purpose }); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.Purpose).HasMaxLength(32); entity.Property(row => row.DefinitionJson).HasColumnType("jsonb");
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<AiModelRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.ModelId }).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<AiCredentialRecord>(entity =>
        {
            entity.ToTable("ai_provider_credentials", table => table.HasCheckConstraint("ck_ai_credential_bytes", "octet_length(protected_value) BETWEEN 1 AND 65536"));
            entity.HasKey(row => new { row.OwnerSubject, row.ConnectionId }); entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.HasOne<AiConnectionRecord>().WithOne().HasForeignKey<AiCredentialRecord>(row => new { row.OwnerSubject, row.ConnectionId }).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

internal sealed class AiRegistryRecord { public required string OwnerSubject { get; init; } public long Version { get; set; } }
internal sealed class AiProviderRecord
{
    public required string OwnerSubject { get; init; } public Guid Id { get; init; }
    public long Version { get; set; } public required string DefinitionJson { get; set; }
}
internal sealed class AiConnectionRecord
{
    public required string OwnerSubject { get; init; } public Guid Id { get; init; } public Guid ProviderId { get; set; }
    public long Version { get; set; } public required string DefinitionJson { get; set; }
}
internal sealed class AiModelRecord
{
    public required string OwnerSubject { get; init; } public Guid Id { get; init; } public Guid ConnectionId { get; set; }
    public long Version { get; set; } public required string DefinitionJson { get; set; }
}
internal sealed class AiPurposeRecord
{
    public required string OwnerSubject { get; init; } public required string Purpose { get; init; } public Guid ModelId { get; set; }
    public long Version { get; set; } public required string DefinitionJson { get; set; }
}
internal sealed class AiCredentialRecord
{
    public required string OwnerSubject { get; init; } public Guid ConnectionId { get; init; } public required byte[] ProtectedValue { get; set; }
}
