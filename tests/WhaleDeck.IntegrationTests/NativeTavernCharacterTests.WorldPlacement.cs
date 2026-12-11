using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task WorldDestinationsComposeFromTheOwnersPersistedSnapshotWithoutRewritingPrivateData()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("placement-owner-" + Guid.NewGuid().ToString("N"));
        var peer = Actor("placement-peer-" + Guid.NewGuid().ToString("N"));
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
        await characters.SaveAsync(owner, role, new(0, new("旅人", "", "", "", "saved {{outlet::slot}}", [], "<START>\nbase {{char}}")), token);
        await characters.SaveAsync(peer, role, new(0, new("Peer role", "", "", "", "peer greeting", [], "")), token);
        await conversations.CreateAsync(owner, chat, role, "private placement", now, static _ => Task.CompletedTask, token);
        await conversations.CreateAsync(peer, chat, role, "peer placement", now, static _ => Task.CompletedTask, token);
        using var outlet = JsonDocument.Parse("""{"outletName":"slot"}""");
        string[] labels = ["before", "after", "note-before", "note-after", "depth", "front", "tail", "value"];
        var draft = new TavernWorldBookDraft("Owner destinations", "", labels.Select((label, position) =>
            new TavernWorldEntry(position, [], [], label, label + " {{char}}", Constant: true,
                Position: position, Depth: 0, Role: 2, Source: position == 7 ? outlet.RootElement.Clone() : null)).ToArray());
        var saved = await books.SaveAsync(owner, book, new(0, draft), "save", now, AuthorizeOwner, token);
        await books.SaveAsync(peer, book, new(0, new("Peer destinations", "", [new(0, [], [], "peer", "FOREIGN_BODY", Constant: true)])),
            "save", now, AuthorizePeer, token);
        await bindings.SaveAsync(owner, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizeOwner, token);
        await bindings.SaveAsync(peer, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizePeer, token);
        var configured = await settings.SaveAsync(owner, new(0, new(Recursive: true, BudgetPercent: 100, UseGroupScoring: true,
            NotifyOnOverflow: true)), now, AuthorizeOwner, token);
        await AuthorizeOwner(token);
        var snapshot = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var peerSnapshot = (await conversations.ReadContextAsync(peer.Subject, chat, 1, token))!;
        var capped = await settings.SaveAsync(owner, new(configured.Version, configured.Draft with { BudgetCap = 1 }), now, AuthorizeOwner, token);
        var cappedSnapshot = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var quiet = await settings.SaveAsync(owner, new(capped.Version, capped.Draft with { NotifyOnOverflow = false }), now, AuthorizeOwner, token);
        var quietSnapshot = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        var audits = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject || row.ActorSubject == peer.Subject, token);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        var tokenizer = new TavernTextTokenizer();
        TavernWorldPlacementPlan Compose(TavernContextSource input)
        {
            var activation = TavernWorldActivation.EvaluateConfigured(input, null, 10000, TavernTokenizer.Cl100kBase, runtime, tokenizer, token,
                random: () => throw new InvalidOperationException("Constant entries need no probability draws"));
            Assert.False(activation.PromptApplied);
            Assert.Equal(input.WorldBooks!.ScanSettings?.Version ?? 0, activation.SettingsVersion);
            // No regex rules are configured in this composition; the transform is explicit.
            return TavernWorldPlacement.Build(activation, (entry, _) => entry.Content, token);
        }
        var overflow = TavernWorldActivation.EvaluateConfigured(cappedSnapshot, null, 10000, TavernTokenizer.Cl100kBase, runtime, tokenizer, token);
        Assert.Equal(capped.Version, overflow.SettingsVersion); Assert.Equal(1, overflow.TokenBudget);
        Assert.Empty(overflow.Selected); Assert.True(overflow.BudgetOverflowed); Assert.True(overflow.ShowOverflowAlert);
        var silent = TavernWorldActivation.EvaluateConfigured(quietSnapshot, null, 10000, TavernTokenizer.Cl100kBase, runtime, tokenizer, token);
        Assert.Equal(quiet.Version, silent.SettingsVersion); Assert.True(silent.BudgetOverflowed); Assert.False(silent.ShowOverflowAlert);
        var plan = Compose(snapshot);
        Assert.Equal(8, plan.Decisions.Length); Assert.All(plan.Decisions, item => Assert.Equal("placed", item.Status));
        Assert.Equal("before 旅人", plan.Before); Assert.Equal("after 旅人", plan.After);
        Assert.Equal("FOREIGN_BODY", Compose(peerSnapshot).Before);
        Assert.Equal("note-before 旅人\nauthor\nnote-after 旅人", TavernWorldPlacement.ApplyAuthorNote("author", true, plan, token));
        Assert.Equal("author", TavernWorldPlacement.ApplyAuthorNote("author", false, plan, token));
        var macros = new TavernIdentityMacros(snapshot, null, token);
        string Substitute(string text) => TavernWorldPlacement.ExpandOutlets(macros.Expand(text), plan, token);
        var initial = TavernWorldExamples.Parse(Substitute(snapshot.Character.Examples), true, false, "", Substitute, token);
        Assert.Equal(["<START>\nfront 旅人\n", "<START>\nbase 旅人\n", "<START>\ntail 旅人\n"],
            TavernWorldExamples.Apply(initial, plan, true, false, "", Substitute, Substitute, token));
        Assert.Equal("X value 旅人 Y", Substitute("X {{outlet::slot}} Y"));
        var history = snapshot.Messages.Select(item => new TavernContextItem("history", item.Speaker == "user" ? "user" : "assistant",
            item.Text, tokenizer.Count(item.Text, TavernTokenizer.Cl100kBase), item.Id, item.Name)).ToArray();
        var injected = TavernWorldPlacement.InjectHistory(history, plan, false, "我", snapshot.Character.Name, Substitute,
            tokenizer, TavernTokenizer.Cl100kBase, token);
        Assert.Equal(2, injected.Length); Assert.Same(Assert.Single(history), injected[0]);
        Assert.Equal("saved {{outlet::slot}}", injected[0].Content);
        Assert.Equal("depth 旅人", injected[1].Content); Assert.Equal("assistant", injected[1].Role);
        Assert.Equal("旅人", injected[1].Name); Assert.Null(injected[1].MessageId);
        Assert.Equal(tokenizer.Count("depth 旅人", TavernTokenizer.Cl100kBase), injected[1].TextTokens);
        await AuthorizeOwner(token);
        var reopened = (await conversations.ReadContextAsync(owner.Subject, chat, 1, token))!;
        Assert.Equal("saved {{outlet::slot}}", Assert.Single(reopened.Messages).Text);
        Assert.Equal(1L, reopened.Conversation.Version); Assert.Equal("<START>\nbase {{char}}", reopened.Character.Examples);
        Assert.Equal(saved.Version, Assert.Single(reopened.WorldBooks!.Books).Version);
        Assert.Equal(labels.Select(label => label + " {{char}}"), reopened.WorldBooks.Books[0].Draft.Entries!.Select(item => item.Content));
        Assert.Equal("slot", reopened.WorldBooks.Books[0].Draft.Entries![7].Source!.Value.GetProperty("outletName").GetString());
        Assert.Equal(audits, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject || row.ActorSubject == peer.Subject, token));
        identities.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => characters.GetAsync(owner, role, token));
    }
}
