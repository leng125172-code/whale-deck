using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WebsitePublicationDelivery> WebsitePublicationDeliveries => Set<WebsitePublicationDelivery>();

    private static void ConfigureWebsitePublicationDeliveries(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WebsitePublicationDelivery>(entity =>
        {
            entity.ToTable("website_publication_deliveries", table =>
            {
                table.HasCheckConstraint("ck_website_publication_delivery_json", "octet_length(envelope_json) BETWEEN 2 AND 2097152 AND jsonb_typeof(envelope_json::jsonb) = 'object' AND envelope_sha256 = encode(sha256(convert_to(envelope_json,'UTF8')),'hex')");
                table.HasCheckConstraint("ck_website_publication_delivery_time", "expires_at_utc = created_at_utc + interval '5 minutes'");
            });
            entity.HasKey(row => row.PlanId); entity.Property(row => row.PlanId).ValueGeneratedNever();
            entity.Property(row => row.EnvelopeJson).HasColumnType("text"); entity.Property(row => row.EnvelopeSha256).HasMaxLength(64);
            entity.HasOne<WebsitePublicationPlan>().WithOne().HasForeignKey<WebsitePublicationDelivery>(row => row.PlanId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
