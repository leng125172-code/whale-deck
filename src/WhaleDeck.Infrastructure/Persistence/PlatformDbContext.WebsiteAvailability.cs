using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    private static void ConfigureWebsiteAvailability(ModelBuilder builder)
    {
        builder.Entity<WebsiteAvailabilityMonitor>(entity =>
        {
            entity.ToTable("website_availability_monitors", table =>
            {
                table.HasCheckConstraint("ck_website_monitor_schedule", """
                    (revision > 0 AND published_version > 0 AND length(btrim(owner_subject)) > 0
                    AND listener_index BETWEEN 0 AND 15 AND hostname_index BETWEEN 0 AND 31
                    AND ((state IN ('Disabled','Paused') AND protected_grant IS NULL AND due_at_utc IS NULL AND lease IS NULL)
                       OR (state IN ('Pending','Up','Down','Indeterminate') AND due_at_utc IS NOT NULL
                           AND octet_length(protected_grant) BETWEEN 1 AND 16384))
                    AND ((lease IS NULL) = (lease_until_utc IS NULL))) IS TRUE
                    """);
                table.HasCheckConstraint("ck_website_monitor_issue", """
                    ((issue_code IS NULL AND paused_at_utc IS NULL)
                    OR (state = 'Paused' AND paused_at_utc IS NOT NULL AND last_result IS NULL
                        AND issue_code IN ('AdministratorRequired','RuntimeChanged','AuthorizationRequired'))
                    OR (state IN ('Pending','Up','Down','Indeterminate') AND paused_at_utc IS NULL
                        AND last_result = 'CheckFailed' AND issue_code = 'IdentityUnavailable')) IS TRUE
                    """);
                table.HasCheckConstraint("ck_website_monitor_sample", """
                    (consecutive_failures BETWEEN 0 AND 2 AND
                    ((last_result IS NULL AND last_status IS NULL AND checked_at_utc IS NULL AND consecutive_failures = 0)
                    OR (checked_at_utc IS NOT NULL AND
                     ((last_result = 'Response' AND last_status BETWEEN 200 AND 599)
                     OR (last_result IN ('Timeout','ConnectionFailed','TlsFailed','GenerationMismatch','CheckFailed')
                         AND last_status IS NULL))))) IS TRUE
                    """);
            });
            entity.HasKey(row => row.SiteId);
            entity.Property(row => row.SiteId).ValueGeneratedNever();
            entity.HasOne<WebsitePublishedSite>().WithOne().HasForeignKey<WebsiteAvailabilityMonitor>(row => row.SiteId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.LastResult).HasMaxLength(24);
            entity.Property(row => row.IssueCode).HasMaxLength(32);
            entity.HasIndex(row => new { row.DueAtUtc, row.SiteId });
        });
    }
}
