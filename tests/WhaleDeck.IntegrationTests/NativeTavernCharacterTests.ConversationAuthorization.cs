using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public Task ConversationCreationRejectsRevocationBeforeCommit() => VerifyConversationRevocation(false);

    [NativeTavernPostgresFact]
    public Task ConversationAppendRejectsRevocationBeforeCommit() => VerifyConversationRevocation(true);

    private static async Task VerifyConversationRevocation(bool append)
    {
        var token = CancellationToken.None; var directory = new Directory();
        var owner = Actor("conversation-auth-" + Guid.NewGuid().ToString("N"));
        var gate = new ConversationCommitGate(() => directory.RevokedSubject = owner.Subject);
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options);
        await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var role = Guid.NewGuid(); await access.SaveAsync(owner, role, new(0, new("Auth role", "", "", "", "hello", [], "")), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System); var id = Guid.NewGuid();
        var version = 1L;
        if (append) version = (await chats.CreateAsync(owner, id, new(role, "Before"), token)).Version;
        var before = await ConversationWriteCountsAsync(db, owner.Subject, token);
        gate.Armed = true;
        var error = await Record.ExceptionAsync(async () =>
        {
            if (append) await chats.AppendAsync(owner, id, new(Guid.NewGuid(), version, "MUST NOT APPEND"), token);
            else await chats.CreateAsync(owner, id, new(role, "MUST NOT CREATE"), token);
        });
        await using var reopened = new PlatformDbContext(options);
        var after = await ConversationWriteCountsAsync(reopened, owner.Subject, token);
        Assert.True(error is UnauthorizedAccessException && before == after,
            $"Expected current-access rejection and unchanged rows; error={error?.GetType().Name ?? "none"}, before={before}, after={after}.");
    }

    private static async Task<ConversationWriteCounts> ConversationWriteCountsAsync(PlatformDbContext db, string owner, CancellationToken token)
        => await db.Database.SqlQuery<ConversationWriteCounts>($"""
            SELECT (SELECT count(*) FROM tavern_conversations WHERE owner_subject={owner})::integer AS "Chats",
                   (SELECT count(*) FROM tavern_messages WHERE owner_subject={owner})::integer AS "Messages",
                   (SELECT count(*) FROM audit_events WHERE actor_subject={owner})::integer AS "Audits"
            """).SingleAsync(token);

    private sealed record ConversationWriteCounts(int Chats, int Messages, int Audits);
    private sealed class ConversationCommitGate(Action action) : SaveChangesInterceptor
    {
        internal bool Armed { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed) { Armed = false; action(); }
            return ValueTask.FromResult(result);
        }
    }
}
