using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task RecursiveActivationConsumesTheOwnersRealConsistentSnapshotWithoutWritingPromptOrHistory()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("activation-owner-" + Guid.NewGuid().ToString("N"));
        var peer = Actor("activation-peer-" + Guid.NewGuid().ToString("N"));
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions();
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var characters = new TavernCharacters(new(UseGroup.ToString("D")), identities, sessions,
            new TavernCharacterRepository(db), TimeProvider.System, previews);
        var conversations = new TavernConversationRepository(db);
        var books = new TavernWorldBookRepository(db);
        var bindings = new TavernWorldBookBindingRepository(db);
        var settings = new TavernWorldScanSettingsRepository(db);
        async Task AuthorizeOwner(CancellationToken ct) { await characters.GetAsync(owner, role, ct); }
        async Task AuthorizePeer(CancellationToken ct) { await characters.GetAsync(peer, role, ct); }
        await characters.SaveAsync(owner, role, new(0, new("数据库旅人", "", "", "", "seed", [], "")), token);
        await characters.SaveAsync(peer, role, new(0, new("Peer role", "", "", "", "peer seed", [], "")), token);
        await conversations.CreateAsync(owner, chat, role, "private activation", now, static _ => Task.CompletedTask, token);
        await conversations.CreateAsync(peer, chat, role, "peer activation", now, static _ => Task.CompletedTask, token);
        using var priority = JsonDocument.Parse("""{"group":"g","groupOverride":true}""");
        using var ordinary = JsonDocument.Parse("""{"group":"g"}""");
        using var delay = JsonDocument.Parse("""{"delayUntilRecursion":2}""");
        var draft = new TavernWorldBookDraft("Owner book", "", [
            new(0, ["seed"], [], "seed", "one"),
            new(1, ["one"], [], "priority", "two {{char}}", Source: priority.RootElement.Clone()),
            new(2, ["one"], [], "loser", "MUST_NOT_SELECT", Source: ordinary.RootElement.Clone()),
            new(3, ["two 数据库旅人"], [], "recursive", "three", Source: delay.RootElement.Clone())]);
        var saved = await books.SaveAsync(owner, book, new(0, draft), "save", now, AuthorizeOwner, token);
        await books.SaveAsync(peer, book, new(0, new("Peer book", "", [new(0, [], [], "peer", "FOREIGN_BODY", Constant: true)])),
            "save", now, AuthorizePeer, token);
        await bindings.SaveAsync(owner, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizeOwner, token);
        await bindings.SaveAsync(peer, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizePeer, token);
        await settings.SaveAsync(owner, new(0, new(Depth: 1, IncludeNames: false)), now, AuthorizeOwner, token);
        await settings.SaveAsync(peer, new(0, new(Depth: 1, IncludeNames: false)), now, AuthorizePeer, token);
        await characters.GetAsync(owner, role, token);
        var snapshot = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var peerSnapshot = (await conversations.ReadContextAsync(peer.Subject, chat, 1, token))!;
        Assert.Equal(saved.Version, Assert.Single(snapshot.WorldBooks!.Books).Version);
        Assert.Equal("seed", Assert.Single(snapshot.Messages).Text);
        await books.SaveAsync(owner, book, new(saved.Version, draft with { Entries = [draft.Entries![0] with { Content = "changed" }] }),
            "save", now, AuthorizeOwner, token);
        var later = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var audits = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject || row.ActorSubject == peer.Subject, token);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        TavernWorldActivationResult Evaluate(TavernContextSource input) => TavernWorldActivation.Evaluate(input, null,
            new(new(1000, 100), Recursive: true), runtime, new ActivationLengthTokenizer(), token,
            random: () => throw new InvalidOperationException("Priority and singleton paths need no random draws"));
        var original = Evaluate(snapshot);
        Assert.Equal(["one", "two 数据库旅人", "three"], original.Selected.Select(item => item.Content));
        Assert.All(original.Selected, item => Assert.Equal(1L, item.Source.Book.Version));
        Assert.False(original.PromptApplied);
        Assert.Equal("FOREIGN_BODY", Assert.Single(Evaluate(peerSnapshot).Selected).Content);
        var fresh = Evaluate(later);
        Assert.Equal("changed", Assert.Single(fresh.Selected).Content);
        Assert.Equal(2L, Assert.Single(fresh.Selected).Source.Book.Version);
        Assert.Equal("two {{char}}", snapshot.WorldBooks.Books[0].Draft.Entries![1].Content);
        Assert.Equal(audits, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject || row.ActorSubject == peer.Subject, token));
        var reopened = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        Assert.Equal("seed", Assert.Single(reopened.Messages).Text); Assert.Equal(1L, reopened.Conversation.Version);
        Assert.Equal("changed", Assert.Single(reopened.WorldBooks!.Books).Draft.Entries![0].Content);
        identities.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => characters.GetAsync(owner, role, token));
    }

    private sealed class ActivationLengthTokenizer : ITavernTextTokenizer
    { public int Count(string text, TavernTokenizer encoding) => text.Length; }
}
