using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteCertificatePublicReader(PlatformDbContext db) : IWebsiteCertificatePublicReader
{
    public Task<WebsiteCertificatePublicMaterial?> ReadAsync(string owner, Guid id, CancellationToken token)
    {
        // The second read must observe replacement/deletion, rather than an old transaction snapshot.
        if (db.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_CHECK_REQUIRES_CURRENT_READ");
        return db.WebsiteCertificates.AsNoTracking().Where(row => row.OwnerSubject == owner && row.Id == id && row.State == "Active")
            .Select(row => new WebsiteCertificatePublicMaterial(row.OwnerSubject, row.Id, row.Version,
                row.CertificateChainPem, row.InformationJson, row.PublicSha256)).SingleOrDefaultAsync(token);
    }
}
