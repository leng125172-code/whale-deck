using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsitePublicationDeliveryRetentionRepository(PlatformDbContext db) : IWebsitePublicationDeliveryRetention
{
    public Task<int> RetireAsync(int take, CancellationToken token)
    {
        if (take is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(take));
        if (db.Database.CurrentTransaction is not null) return Retire(take, token);
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var count = await Retire(take, token);
            await transaction.CommitAsync(token); return count;
        });
    }

    private Task<int> Retire(int take, CancellationToken token) => db.Database
        .SqlQuery<int>($"SELECT retire_website_publication_deliveries({take}) AS \"Value\"").SingleAsync(token);
}
