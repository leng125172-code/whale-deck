using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task TimedEffectsPersistWithContextFencesAndRollbackAfterCurrentAccessRevocation()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection(), builder => builder.EnableRetryOnFailure(3)).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("timed-owner-" + Guid.NewGuid().ToString("N")); var peer = Actor("timed-peer-" + Guid.NewGuid().ToString("N"));
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions();
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        TavernCharacters Characters(PlatformDbContext context) => new(new(UseGroup.ToString("D")), identities, sessions,
            new TavernCharacterRepository(context), TimeProvider.System, previews);
        var characters = Characters(db); var conversations = new TavernConversationRepository(db);
        var books = new TavernWorldBookRepository(db); var bindings = new TavernWorldBookBindingRepository(db);
        var settings = new TavernWorldScanSettingsRepository(db); var repository = new TavernWorldTimedRepository(db);
        var service = new TavernWorldTimedActivation(characters, conversations, repository, new TavernWorldKeywordRuntimeFactory(),
            new TavernTextTokenizer(), new(TimeProvider.System, new TavernTimeFormatterFactory()));
        async Task Authorize(CancellationToken ct) { await characters.GetAsync(owner, role, ct); }
        async Task AuthorizePeer(CancellationToken ct) { await characters.GetAsync(peer, role, ct); }
        await characters.SaveAsync(owner, role, new(0, new("Timed role", "", "", "", "seed", [], "")), token);
        await characters.SaveAsync(peer, role, new(0, new("Peer role", "", "", "", "peer seed", [], "")), token);
        var current = await conversations.CreateAsync(owner, chat, role, "Timed chat", now, static _ => Task.CompletedTask, token);
        await conversations.CreateAsync(peer, chat, role, "Peer chat", now, static _ => Task.CompletedTask, token);
        using var metadata = JsonDocument.Parse("""{"sticky":2,"cooldown":3,"delay":2,"vendor":{"preserved":true}}""");
        var entry = new TavernWorldEntry(42, ["seed"], [], "timed", "TIMED_BODY", Source: metadata.RootElement.Clone());
        var draft = new TavernWorldBookDraft("Timed book", "", [entry]);
        await books.SaveAsync(owner, book, new(0, draft), "save", now, Authorize, token);
        await books.SaveAsync(peer, book, new(0, new("Peer book", "", [new(42, [], [], "peer", "FOREIGN_BODY", Constant: true)])),
            "save", now, AuthorizePeer, token);
        await bindings.SaveAsync(owner, "global", Guid.Empty, new(0, 0, [book]), now, Authorize, token);
        await bindings.SaveAsync(peer, "global", Guid.Empty, new(0, 0, [book]), now, AuthorizePeer, token);
        await settings.SaveAsync(owner, new(0, new(Depth: 1, IncludeNames: false)), now, Authorize, token);
        Task<TavernWorldTimedCommit> Prepare() => service.PrepareAsync(owner, chat, current.Version, 10000, TavernTokenizer.Cl100kBase, "normal", token);
        async Task<TavernContextSource> Source() => (await conversations.ReadContextAsync(owner.Subject, chat, current.Version, token))!;
        var first = await Prepare(); Assert.Empty(first.Activation.Selected); Assert.Equal(1L, first.Version);
        Assert.NotNull(first.MacroTime); Assert.Equal("UTC", first.MacroTime.TimeZoneId);
        var added = Guid.NewGuid(); current = await conversations.AppendAsync(owner, chat, added, current.Version, "seed", now, static _ => Task.CompletedTask, token);
        var activated = await Prepare(); Assert.Equal("TIMED_BODY", Assert.Single(activated.Activation.Selected).Content);
        var persisted = await Source(); Assert.Equal(2L, persisted.TimedWorld!.Version);
        Assert.Equal(2, Assert.Single(persisted.TimedWorld.State.Sticky).Start);
        Assert.Equal(4, Assert.Single(persisted.TimedWorld.State.Sticky).End);
        current = await conversations.AppendAsync(owner, chat, Guid.NewGuid(), current.Version, "unrelated", now, static _ => Task.CompletedTask, token);
        Assert.Single((await Prepare()).Activation.Selected); // Sticky bypasses absent current keywords.
        current = await conversations.AppendAsync(owner, chat, Guid.NewGuid(), current.Version, "unrelated", now, static _ => Task.CompletedTask, token);
        Assert.Empty((await Prepare()).Activation.Selected);
        var ended = await Source(); Assert.Empty(ended.TimedWorld!.State.Sticky);
        var cooldown = Assert.Single(ended.TimedWorld.State.Cooldown);
        Assert.True(cooldown.Protected); Assert.Equal(4, cooldown.Start); Assert.Equal(7, cooldown.End);
        Assert.Empty((await Prepare()).Activation.Selected);
        Assert.Equal(cooldown, Assert.Single((await Source()).TimedWorld!.State.Cooldown));
        var branchId = Guid.NewGuid();
        await conversations.CreateBranchAsync(owner, branchId, new(chat, added, "branch"), current.Version, "Timed branch", now, static _ => Task.CompletedTask, token);
        var branch = (await conversations.ReadContextAsync(owner.Subject, branchId, 1, token))!;
        Assert.Equal(1L, branch.TimedWorld!.Version); Assert.Equal(2, branch.Messages.Length);
        Assert.Equal(cooldown, Assert.Single(branch.TimedWorld.State.Cooldown));
        var branchTimeline = TavernWorldTimedEffects.Create(branch, token);
        Assert.True(branchTimeline.Facts[new(book, 42)].Cooldown); // Protected restart follows the pinned rewind rule.
        for (var index = 0; index < 3; index++)
            current = await conversations.AppendAsync(owner, chat, Guid.NewGuid(), current.Version, index == 2 ? "seed" : "unrelated", now, static _ => Task.CompletedTask, token);
        Assert.Single((await Prepare()).Activation.Selected);
        Assert.Equal(7, Assert.Single((await Source()).TimedWorld!.State.Sticky).Start);

        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        TavernWorldTimedPreparation Plan(TavernContextSource source, bool dryRun = false) => TavernWorldActivation.EvaluateTimedConfigured(source, null,
            10000, TavernTokenizer.Cl100kBase, runtime, new TavernTextTokenizer(), token, random: () => 0, dryRun: dryRun);
        var old = Plan(await Source());
        var savedSettings = await settings.ReadAsync(owner.Subject, token);
        await settings.SaveAsync(owner, new(savedSettings.Version, savedSettings.Draft with { BudgetCap = 99 }), now, Authorize, token);
        Assert.Equal("TAVERN_WORLD_TIMED_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.CommitAsync(owner, chat, current.Version, old, null, now, Authorize, token))).Message);
        var candidate = Plan(await Source());
        var stateBefore = (await Source()).TimedWorld!;
        var auditsBefore = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject && row.Action == "tavern.worldbook.timed-activation", token);
        var authorizations = 0;
        async Task RevokeBeforeCommit(CancellationToken ct)
        {
            if (++authorizations == 2) identities.RevokedSubject = owner.Subject;
            await characters.GetAsync(owner, role, ct);
        }
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.CommitAsync(owner, chat, current.Version, candidate,
            null, now, RevokeBeforeCommit, token));
        identities.RevokedSubject = null;
        Assert.Equal(2, authorizations);
        Assert.Equal(JsonSerializer.Serialize(stateBefore), JsonSerializer.Serialize((await Source()).TimedWorld));
        Assert.Equal(auditsBefore, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject && row.Action == "tavern.worldbook.timed-activation", token));

        // Two independent connections compete for the identical frozen plan: one version may commit.
        async Task<bool> Race()
        {
            await using var connection = new PlatformDbContext(options); var access = Characters(connection);
            async Task Check(CancellationToken ct) { await access.GetAsync(owner, role, ct); }
            try { await new TavernWorldTimedRepository(connection).CommitAsync(owner, chat, current.Version, candidate, null, now, Check, token); return true; }
            catch (InvalidOperationException error) when (error.Message == "TAVERN_WORLD_TIMED_CHANGED") { return false; }
        }
        var results = await Task.WhenAll(Race(), Race()); Assert.Equal(1, results.Count(value => value));
        Assert.Equal(stateBefore.Version + 1, (await Source()).TimedWorld!.Version);
        Assert.Equal(auditsBefore + 1, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject && row.Action == "tavern.worldbook.timed-activation", token));
        var previousConversationVersion = current.Version; var oldTranscript = Plan(await Source());
        current = await conversations.AppendAsync(owner, chat, Guid.NewGuid(), current.Version, "changed transcript", now, static _ => Task.CompletedTask, token);
        Assert.Equal("TAVERN_CHAT_VERSION_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CommitAsync(owner,
            chat, previousConversationVersion, oldTranscript, null, now, Authorize, token))).Message);
        var beforeCancellation = (await Source()).TimedWorld!; var cancellationPlan = Plan(await Source());
        var cancellationAudits = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject && row.Action == "tavern.worldbook.timed-activation", token);
        using (var stop = new CancellationTokenSource())
        {
            var checks = 0;
            async Task CancelBeforeCommit(CancellationToken ct)
            {
                if (++checks == 2) stop.Cancel();
                await characters.GetAsync(owner, role, ct);
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.CommitAsync(owner, chat, current.Version,
                cancellationPlan, null, now, CancelBeforeCommit, stop.Token));
            Assert.Equal(2, checks);
        }
        Assert.Equal(JsonSerializer.Serialize(beforeCancellation), JsonSerializer.Serialize((await Source()).TimedWorld));
        Assert.Equal(cancellationAudits, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject && row.Action == "tavern.worldbook.timed-activation", token));
        var oldBook = Plan(await Source());
        await books.SaveAsync(owner, book, new(1, draft with { Entries = [entry with { Content = "CHANGED_BODY" }] }), "save", now, Authorize, token);
        Assert.Equal("TAVERN_WORLD_TIMED_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CommitAsync(owner,
            chat, current.Version, oldBook, null, now, Authorize, token))).Message);
        var dry = Plan(await Source(), dryRun: true);
        await Assert.ThrowsAsync<ArgumentException>(() => repository.CommitAsync(owner, chat, current.Version, dry, null, now, Authorize, token));
        var peerSource = (await conversations.ReadContextAsync(peer.Subject, chat, 1, token))!;
        Assert.Equal(0L, peerSource.TimedWorld!.Version);
        Assert.Equal("FOREIGN_BODY", Assert.Single(Plan(peerSource).Activation.Selected).Content);
        var foreignPlan = Plan(await Source());
        Assert.Equal("TAVERN_WORLD_TIMED_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CommitAsync(peer,
            chat, 1, foreignPlan, null, now, AuthorizePeer, token))).Message);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.PrepareAsync(peer, branchId, 1, 10000, TavernTokenizer.Cl100kBase, "normal", token));
        sessions.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Prepare()); sessions.RevokedSubject = null;

        var importId = Guid.NewGuid();
        var jsonl = "{\"chat_metadata\":{\"timedWorldInfo\":{\"sticky\":{\"forged\":{\"hash\":\"client\",\"start\":0,\"end\":99999}}}}}\n" +
            "{\"name\":\"imported\",\"is_user\":true,\"is_system\":false,\"mes\":\"seed\",\"send_date\":\"2026-12-10T00:00:00Z\"}\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(jsonl));
        var archive = await TavernChatJsonl.ReadAsync(stream, now, token);
        await conversations.ImportJsonlAsync(owner, importId, role, archive, now, static _ => Task.CompletedTask, token);
        var imported = (await conversations.ReadContextAsync(owner.Subject, importId, 1, token))!;
        Assert.Equal(0L, imported.TimedWorld!.Version); Assert.Empty(imported.TimedWorld.State.Sticky);
        Assert.Empty(Plan(imported).Activation.Selected); // Delay is derived from the real one-message transcript.
        var exported = await conversations.ExportJsonlAsync(owner.Subject, importId, 1, token);
        Assert.Contains("forged", Encoding.UTF8.GetString(exported));
        Assert.Equal("seed", Assert.Single(imported.Messages).Text);
        await conversations.DeleteAsync(owner, chat, current.Version, now, static _ => Task.CompletedTask, token);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM tavern_world_timed_states WHERE owner_subject={owner.Subject} AND conversation_id={chat}").SingleAsync(token));
        Assert.Equal(1L, (await conversations.ReadContextAsync(owner.Subject, branchId, 1, token))!.TimedWorld!.Version);

        // Only this disposable native database is downgraded; the existing chat transcript survives.
        var migrations = db.Database.GetMigrations().ToArray();
        var timedMigration = Array.FindIndex(migrations, migration => migration.EndsWith("TavernWorldTimedState", StringComparison.Ordinal));
        Assert.True(timedMigration > 0);
        var beforeMessages = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM tavern_messages WHERE owner_subject={owner.Subject}").SingleAsync(token);
        await db.GetService<IMigrator>().MigrateAsync(migrations[timedMigration - 1], token);
        Assert.Equal(beforeMessages, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM tavern_messages WHERE owner_subject={owner.Subject}").SingleAsync(token));
        await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(0L, (await conversations.ReadContextAsync(owner.Subject, branchId, 1, token))!.TimedWorld!.Version);
    }
}
