using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task WorldRegexUsesTheOwnersReopenedSnapshotAndNeverCommitsPartialTransformsOrTimedState()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("regex-owner-" + Guid.NewGuid().ToString("N")); var peer = Actor("regex-peer-" + Guid.NewGuid().ToString("N"));
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions();
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var characters = new TavernCharacters(new(UseGroup.ToString("D")), identities, sessions,
            new TavernCharacterRepository(db), TimeProvider.System, previews);
        var conversations = new TavernConversationRepository(db); var books = new TavernWorldBookRepository(db);
        var bindings = new TavernWorldBookBindingRepository(db);
        async Task Authorize(CancellationToken ct) { await characters.GetAsync(owner, role, ct); }
        async Task AuthorizePeer(CancellationToken ct) { await characters.GetAsync(peer, role, ct); }
        foreach (var actor in new[] { owner, peer })
        {
            await characters.SaveAsync(actor, role, new(0, new(actor == owner ? "a+b" : "peer", "", "", "", "seed {{char}}", [], "")), token);
            await conversations.CreateAsync(actor, chat, role, "regex chat", now, static _ => Task.CompletedTask, token);
        }
        using var metadata = JsonDocument.Parse("""{"sticky":2,"outletName":"slot","vendor":{"raw":true}}""");
        var entry = new TavernWorldEntry(0, ["seed"], [], "entry", "seed {{char}}", Position: 7, Source: metadata.RootElement.Clone());
        await books.SaveAsync(owner, book, new(0, new("owner book", "", [entry])), "save", now, Authorize, token);
        await books.SaveAsync(peer, book, new(0, new("peer book", "", [entry with { Content = "FOREIGN_PRIVATE" }])), "save", now, AuthorizePeer, token);
        await bindings.SaveAsync(owner, "global", Guid.Empty, new(0, 0, [book]), now, Authorize, token);
        await bindings.SaveAsync(peer, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizePeer, token);
        await using var reopened = new PlatformDbContext(options);
        var repository = new TavernConversationRepository(reopened);
        var source = (await repository.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var before = JsonSerializer.Serialize(source);
        using var keyword = new TavernWorldKeywordRuntimeFactory().Create(token);
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, null, 10000, TavernTokenizer.Cl100kBase,
            keyword, new TavernTextTokenizer(), token, random: () => 0);
        Assert.Single(prepared.NextState.Sticky);
        var rule = new TavernRegexScript("rule", "私有替换", "/seed/", "out", [], [5], PromptOnly: true);
        using var runtime = new TavernRegexRuntimeFactory().Create(token);
        var result = TavernWorldRegex.Build(prepared.Activation, new([rule], [], []), new(source, null, token), runtime, token);
        Assert.Equal("out a+b", Assert.Single(result.Plan.Outlets["slot"]));
        var peerSource = (await repository.ReadContextAsync(peer.Subject, chat, 1, token))!;
        Assert.Equal("FOREIGN_PRIVATE", peerSource.WorldBooks!.Books[0].Draft.Entries![0].Content);
        Assert.DoesNotContain("FOREIGN_PRIVATE", result.Plan.Outlets["slot"]);
        Assert.Equal("TAVERN_REGEX_REQUIRES_MACROS", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldRegex.Build(prepared.Activation, new([rule with { ReplaceString = "{{unsupported}}" }], [], []),
                new(source, null, token), runtime, token)).Message);
        Assert.Equal(before, JsonSerializer.Serialize((await repository.ReadContextAsync(owner.Subject, chat, 1, token))!));
        var savedBook = (await new TavernWorldBookRepository(reopened).ReadAsync(owner.Subject, book, token))!;
        Assert.Equal("seed {{char}}", savedBook.Draft.Entries![0].Content);
        Assert.True(savedBook.Draft.Entries[0].Source!.Value.GetProperty("vendor").GetProperty("raw").GetBoolean());
        Assert.Equal(0L, source.TimedWorld?.Version ?? 0);
        identities.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => characters.GetAsync(owner, role, token));
    }
}
