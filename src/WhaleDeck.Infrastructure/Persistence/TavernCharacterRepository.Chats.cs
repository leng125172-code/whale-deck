using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    private sealed record RoleChatActivity
    {
        public required TavernCharacterRecord Role { get; init; }
        public int Count { get; init; }
        public DateTimeOffset? LastActivityAtUtc { get; init; }
    }

    public async Task<TavernCharacterChatStatistics> ChatStatisticsAsync(string owner, Guid id, CancellationToken token) =>
        await WithChatActivity(Visible(owner).AsNoTracking().Where(row => row.Id == id), owner)
            .Select(row => new TavernCharacterChatStatistics(row.Count, row.LastActivityAtUtc)).SingleOrDefaultAsync(token)
        ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");

    private async Task<TavernCharacterPage> SortByChatsAsync(IQueryable<TavernCharacterRecord> rows, string owner,
        TavernCharacterFilter filter, CancellationToken token)
    {
        var activity = WithChatActivity(rows, owner);
        var ordered = filter.Sort switch
        {
            TavernCharacterSort.RecentChats => activity.OrderByDescending(row => row.LastActivityAtUtc != null)
                .ThenByDescending(row => row.LastActivityAtUtc),
            TavernCharacterSort.MostChats => activity.OrderByDescending(row => row.Count),
            _ => activity.OrderBy(row => row.Count),
        };
        var page = await ordered.ThenBy(row => row.Role.Name).ThenBy(row => row.Role.Id)
            .Skip(filter.Offset).Take(filter.Take + 1)
            .Select(row => new TavernCharacterSummary(row.Role.Id, row.Role.Name, row.Role.Version, row.Role.UpdatedAtUtc,
                new TavernCharacterOrganization(row.Role.Favorite, row.Role.LibraryTags), null,
                new TavernCharacterChatStatistics(row.Count, row.LastActivityAtUtc)))
            .ToArrayAsync(token);
        return page.Length > filter.Take ? new(page[..filter.Take], filter.Offset + filter.Take) : new(page, null);
    }

    private IQueryable<RoleChatActivity> WithChatActivity(IQueryable<TavernCharacterRecord> roles, string owner)
    {
        var totals = db.TavernConversations.Where(chat => chat.OwnerSubject == owner && !chat.Deleted)
            .GroupBy(chat => chat.CharacterId)
            .Select(group => new
            {
                CharacterId = group.Key,
                Count = (int?)group.Count(),
                LastActivityAtUtc = (DateTimeOffset?)group.Max(chat => chat.LastActivityAtUtc),
            });
        return from role in roles
               join total in totals on role.Id equals total.CharacterId into matches
               from count in matches.DefaultIfEmpty()
               select new RoleChatActivity
               {
                   Role = role, Count = count!.Count ?? 0, LastActivityAtUtc = count.LastActivityAtUtc
               };
    }
}
