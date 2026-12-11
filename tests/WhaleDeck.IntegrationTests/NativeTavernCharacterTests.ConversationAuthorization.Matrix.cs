using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static readonly string[] ConversationMutationNames = ["create", "branch", "checkpoint", "import", "rename", "delete", "append", "sync-persona", "edit", "swipe", "copy", "move", "remove"];
    private static readonly string[] ConversationReplayNames = ["create", "branch", "checkpoint", "import", "rename", "append", "edit", "swipe", "copy", "move", "remove"];

    [NativeTavernPostgresFact]
    public async Task ConversationMutationMatrixRollsBackCurrentGroupSessionRevocationAndLateCancellation()
    {
        var completed = 0;
        foreach (var name in ConversationMutationNames)
        foreach (var mode in new[] { "group", "session", "cancel" })
        {
            await using var fixture = await ConversationAuthorizationFixture.CreateAsync();
            var operation = fixture.Operation(name);
            var before = await fixture.SnapshotAsync();
            using var cancel = new CancellationTokenSource();
            Exception? error;
            if (mode == "cancel")
            {
                var checkedAtCommit = false;
                error = await Record.ExceptionAsync(() => operation.Repository(_ =>
                {
                    checkedAtCommit = true; cancel.Cancel(); return Task.CompletedTask;
                }, cancel.Token));
                Assert.True(checkedAtCommit, name);
                Assert.IsAssignableFrom<OperationCanceledException>(error);
            }
            else
            {
                fixture.Interrupt = () =>
                {
                    if (mode == "group") fixture.Directory.RevokedSubject = fixture.Owner.Subject;
                    else fixture.Sessions.RevokedSubject = fixture.Owner.Subject;
                };
                fixture.SaveGate.Armed = true;
                error = await Record.ExceptionAsync(() => operation.Service(CancellationToken.None));
                Assert.False(fixture.SaveGate.Armed, name);
                Assert.IsType<UnauthorizedAccessException>(error);
            }
            Assert.Equal(before, await fixture.SnapshotAsync());
            completed++;
        }
        Assert.Equal(39, completed);
    }

    [NativeTavernPostgresFact]
    public async Task ConversationIdempotentAndNoChangeReturnsStillCheckCurrentAccessWithoutExtraWrites()
    {
        var completed = 0;
        foreach (var name in ConversationReplayNames)
        {
            await using var fixture = await ConversationAuthorizationFixture.CreateAsync();
            var operation = await fixture.ReplayAsync(name);
            var before = await fixture.SnapshotAsync();
            // A legitimate retry remains a no-op, including a stale version for idempotent destinations.
            await operation(CancellationToken.None);
            Assert.Equal(before, await fixture.SnapshotAsync());
            fixture.Interrupt = () => fixture.Sessions.RevokedSubject = fixture.Owner.Subject;
            fixture.QueryGate.Armed = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => operation(CancellationToken.None));
            Assert.False(fixture.QueryGate.Armed, name);
            Assert.Equal(before, await fixture.SnapshotAsync());
            completed++;
        }
        Assert.Equal(11, completed);
    }

    [NativeTavernPostgresFact]
    public async Task ConversationReadListAndExportsRejectRevocationAfterTheInitialAccessCheck()
    {
        var completed = 0;
        foreach (var name in new[] { "list", "read", "jsonl", "text" })
        foreach (var session in new[] { false, true })
        {
            await using var fixture = await ConversationAuthorizationFixture.CreateAsync();
            var before = await fixture.SnapshotAsync();
            fixture.Interrupt = () =>
            {
                if (session) fixture.Sessions.RevokedSubject = fixture.Owner.Subject;
                else fixture.Directory.RevokedSubject = fixture.Owner.Subject;
            };
            fixture.QueryGate.Armed = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
            {
                if (name == "list") await fixture.Chats.ListAsync(fixture.Owner, null, 0, 30, CancellationToken.None);
                else if (name == "read") await fixture.Chats.ReadAsync(fixture.Owner, fixture.Chat.Id, null, null, CancellationToken.None);
                else if (name == "jsonl") await fixture.Chats.ExportJsonlAsync(fixture.Owner, fixture.Chat.Id, fixture.Chat.Version, CancellationToken.None);
                else await fixture.Chats.ExportTextAsync(fixture.Owner, fixture.Chat.Id, fixture.Chat.Version, CancellationToken.None);
            });
            Assert.False(fixture.QueryGate.Armed, name);
            Assert.Equal(before, await fixture.SnapshotAsync());
            completed++;
        }
        Assert.Equal(8, completed);
    }

    [NativeTavernPostgresFact]
    public async Task ConversationRemovalAndArchiveImportFreezeCallerArraysBeforeDatabaseReads()
    {
        foreach (var direct in new[] { false, true })
        {
            await using var fixture = await ConversationAuthorizationFixture.CreateAsync();
            var ids = new[] { fixture.First };
            fixture.Interrupt = () => ids[0] = fixture.Second;
            fixture.QueryGate.Armed = true;
            if (direct) await fixture.Repository.RemoveAsync(fixture.Owner, fixture.Chat.Id, fixture.Chat.Version, ids,
                DateTimeOffset.UtcNow, fixture.Authorize, CancellationToken.None);
            else await fixture.Chats.RemoveAsync(fixture.Owner, fixture.Chat.Id, new(fixture.Chat.Version, ids), CancellationToken.None);
            Assert.False(fixture.QueryGate.Armed); Assert.Equal(fixture.Second, ids[0]);
            var detail = (await fixture.Repository.ReadAsync(fixture.Owner.Subject, fixture.Chat.Id, null, null, CancellationToken.None))!;
            Assert.DoesNotContain(detail.Messages, row => row.Id == fixture.First);
            Assert.Contains(detail.Messages, row => row.Id == fixture.Second && row.Text == "second");
        }
        await using var imported = await ConversationAuthorizationFixture.CreateAsync();
        var first = imported.Archive.Messages[0].Text;
        imported.Interrupt = () => imported.Archive.Messages[0] = imported.Archive.Messages[0] with { Text = "MUTATED" };
        imported.QueryGate.Armed = true;
        var id = Guid.NewGuid();
        var result = await imported.Repository.ImportJsonlAsync(imported.Owner, id, imported.Role, imported.Archive,
            DateTimeOffset.UtcNow, imported.Authorize, CancellationToken.None);
        Assert.False(imported.QueryGate.Armed); Assert.Equal("MUTATED", imported.Archive.Messages[0].Text);
        var saved = (await imported.Repository.ReadAsync(imported.Owner.Subject, id, null, result.Version, CancellationToken.None))!;
        Assert.Equal(first, saved.Messages[0].Text);
        await Assert.ThrowsAsync<ArgumentException>(() => imported.Chats.AppendAsync(imported.Owner, imported.Chat.Id,
            new(Guid.NewGuid(), long.MaxValue, "invalid version"), CancellationToken.None));
    }

    private sealed record ConversationMutation(Func<CancellationToken, Task> Service,
        Func<Func<CancellationToken, Task>, CancellationToken, Task> Repository);

    private sealed class ConversationAuthorizationFixture : IAsyncDisposable
    {
        private readonly TavernCardImportPreviews previews = new(TimeProvider.System);
        internal PlatformDbContext Db { get; }
        internal Directory Directory { get; }
        internal Sessions Sessions { get; }
        internal TerminalActor Owner { get; }
        internal TavernCharacters Access { get; }
        internal TavernConversationRepository Repository { get; }
        internal TavernConversations Chats { get; }
        internal Guid Role { get; } = Guid.NewGuid();
        internal Guid Persona { get; } = Guid.NewGuid();
        internal Guid First { get; } = Guid.NewGuid();
        internal Guid Second { get; } = Guid.NewGuid();
        internal Guid Greeting { get; private set; }
        internal TavernConversation Chat { get; private set; } = null!;
        internal TavernChatArchive Archive { get; private set; } = null!;
        internal byte[] ArchiveBytes { get; private set; } = [];
        internal ConversationCommitGate SaveGate { get; }
        internal ConversationQueryGate QueryGate { get; }
        internal Action Interrupt { get; set; } = () => { };
        internal async Task Authorize(CancellationToken token)
        {
            if (!(await Access.AccessAsync(Owner, token)).Allowed) throw new UnauthorizedAccessException();
        }

        private ConversationAuthorizationFixture(PlatformDbContext db, Directory directory, Sessions sessions,
            TerminalActor owner, ConversationCommitGate saveGate, ConversationQueryGate queryGate)
        {
            Db = db; Directory = directory; Sessions = sessions; Owner = owner; SaveGate = saveGate; QueryGate = queryGate;
            Access = new(new(UseGroup.ToString("D")), directory, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
            Repository = new(db); Chats = new(Access, Repository, TimeProvider.System);
        }
        internal static async Task<ConversationAuthorizationFixture> CreateAsync()
        {
            ConversationAuthorizationFixture? fixture = null;
            var saveGate = new ConversationCommitGate(() => fixture!.Interrupt());
            var queryGate = new ConversationQueryGate(() => fixture!.Interrupt());
            var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection(), pg => pg.EnableRetryOnFailure(3))
                .AddInterceptors(saveGate, queryGate).Options;
            fixture = new(new(options), new(), new(), Actor("conversation-matrix-" + Guid.NewGuid().ToString("N")), saveGate, queryGate);
            try { await fixture.SeedAsync(); return fixture; }
            catch { await fixture.DisposeAsync(); throw; }
        }
        private async Task SeedAsync()
        {
            var token = CancellationToken.None; await Db.Database.MigrateAsync(token);
            await Access.SaveAsync(Owner, Role, new(0, new("Auth role", "", "", "", "hello", ["alternate"], "")), token);
            await new TavernPersonas(Access, new TavernPersonaRepository(Db), TimeProvider.System).SaveAsync(Owner,
                new(0, new([new(Persona, "Other", "", "description", "prompt", 0, "system")], null, null, [], false, false)), token);
            Chat = await Chats.CreateAsync(Owner, Guid.NewGuid(), new(Role, "Fixture"), token);
            Greeting = (await Chats.ReadAsync(Owner, Chat.Id, null, null, token)).Messages[0].Id;
            Chat = await Chats.AppendAsync(Owner, Chat.Id, new(First, Chat.Version, "first"), token);
            Chat = await Chats.AppendAsync(Owner, Chat.Id, new(Second, Chat.Version, "second"), token);
            var book = Guid.NewGuid();
            await new TavernWorldBooks(Access, new TavernWorldBookRepository(Db), TimeProvider.System).SaveAsync(Owner,
                book, new(0, new("Fixture book", "", [])), token);
            await new TavernWorldBookBindings(Access, new TavernWorldBookBindingRepository(Db), TimeProvider.System).SaveAsync(Owner,
                "chat", Chat.Id, new(0, Chat.Version, [book]), token);
            var state = JsonSerializer.Serialize(TavernWorldTimedState.Empty); var now = DateTimeOffset.UtcNow;
            await Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tavern_world_timed_states(owner_subject,conversation_id,version,state_json,updated_at_utc) VALUES({Owner.Subject},{Chat.Id},1,CAST({state} AS jsonb),{now})", token);
            ArchiveBytes = await Chats.ExportJsonlAsync(Owner, Chat.Id, Chat.Version, token);
            await using var stream = new MemoryStream(ArchiveBytes);
            Archive = await TavernChatJsonl.ReadAsync(stream, now, token);
        }
        internal ConversationMutation Operation(string name)
        {
            var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow; var chat = Chat; var person = new TavernPersonaSelection(Persona, 1);
            return name switch
            {
                "create" => new(t => Chats.CreateAsync(Owner, id, new(Role, "New"), t), (a, t) => Repository.CreateAsync(Owner, id, Role, "New", now, a, t)),
                "branch" or "checkpoint" => new(t => Chats.CreateBranchAsync(Owner, chat.Id, id, new(chat.Version, First, "Child", name), t),
                    (a, t) => Repository.CreateBranchAsync(Owner, id, new(chat.Id, First, name), chat.Version, "Child", now, a, t)),
                "import" => new(async t => { await using var stream = new MemoryStream(ArchiveBytes); await Chats.ImportJsonlAsync(Owner, id, Role, stream, t); },
                    (a, t) => Repository.ImportJsonlAsync(Owner, id, Role, Archive, now, a, t)),
                "rename" => new(t => Chats.RenameAsync(Owner, chat.Id, new(chat.Version, "Changed"), t), (a, t) => Repository.RenameAsync(Owner, chat.Id, chat.Version, "Changed", now, a, t)),
                "delete" => new(t => Chats.DeleteAsync(Owner, chat.Id, chat.Version, t), (a, t) => Repository.DeleteAsync(Owner, chat.Id, chat.Version, now, a, t)),
                "append" => new(t => Chats.AppendAsync(Owner, chat.Id, new(id, chat.Version, "New"), t), (a, t) => Repository.AppendAsync(Owner, chat.Id, id, chat.Version, "New", now, a, t)),
                "sync-persona" => new(t => Chats.SyncPersonaAsync(Owner, chat.Id, new(chat.Version, person), t), (a, t) => Repository.SyncPersonaAsync(Owner, chat.Id, chat.Version, person, now, a, t)),
                "edit" => new(t => Chats.EditAsync(Owner, chat.Id, First, new(chat.Version, "Changed", true), t), (a, t) => Repository.EditAsync(Owner, chat.Id, First, chat.Version, "Changed", true, now, a, t)),
                "swipe" => new(t => Chats.SelectSwipeAsync(Owner, chat.Id, Greeting, new(chat.Version, 1), t), (a, t) => Repository.SelectSwipeAsync(Owner, chat.Id, Greeting, chat.Version, 1, now, a, t)),
                "copy" => new(t => Chats.CopyAsync(Owner, chat.Id, First, new(id, chat.Version), t), (a, t) => Repository.CopyAsync(Owner, chat.Id, First, id, chat.Version, now, a, t)),
                "move" => new(t => Chats.MoveAsync(Owner, chat.Id, Second, new(chat.Version, "up"), t), (a, t) => Repository.MoveAsync(Owner, chat.Id, Second, chat.Version, true, now, a, t)),
                "remove" => new(t => Chats.RemoveAsync(Owner, chat.Id, new(chat.Version, [First]), t), (a, t) => Repository.RemoveAsync(Owner, chat.Id, chat.Version, [First], now, a, t)),
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
        }
        internal async Task<Func<CancellationToken, Task>> ReplayAsync(string name)
        {
            var chat = Chat; var id = Guid.NewGuid();
            if (name == "create") return t => Chats.CreateAsync(Owner, chat.Id, new(Role, "Fixture"), t);
            if (name is "branch" or "checkpoint")
            {
                var command = new CreateTavernBranch(chat.Version, First, "Replay", name);
                await Chats.CreateBranchAsync(Owner, chat.Id, id, command, CancellationToken.None);
                return t => Chats.CreateBranchAsync(Owner, chat.Id, id, command, t);
            }
            if (name == "import")
            {
                async Task Import(CancellationToken token) { await using var stream = new MemoryStream(ArchiveBytes); await Chats.ImportJsonlAsync(Owner, id, Role, stream, token); }
                await Import(CancellationToken.None); return Import;
            }
            if (name == "rename") return t => Chats.RenameAsync(Owner, chat.Id, new(chat.Version, "Fixture"), t);
            if (name == "append") return t => Chats.AppendAsync(Owner, chat.Id, new(First, 1, "first"), t);
            if (name == "edit") return t => Chats.EditAsync(Owner, chat.Id, First, new(chat.Version, "first", false), t);
            if (name == "swipe") return t => Chats.SelectSwipeAsync(Owner, chat.Id, Greeting, new(chat.Version, 0), t);
            if (name == "copy")
            {
                var command = new CopyTavernMessage(id, chat.Version);
                await Chats.CopyAsync(Owner, chat.Id, First, command, CancellationToken.None);
                return t => Chats.CopyAsync(Owner, chat.Id, First, command, t);
            }
            if (name == "move") return t => Chats.MoveAsync(Owner, chat.Id, Greeting, new(chat.Version, "up"), t);
            if (name == "remove")
            {
                var command = new RemoveTavernMessages(chat.Version, [First]);
                await Chats.RemoveAsync(Owner, chat.Id, command, CancellationToken.None);
                return t => Chats.RemoveAsync(Owner, chat.Id, command, t);
            }
            throw new ArgumentOutOfRangeException(nameof(name));
        }
        internal async Task<string> SnapshotAsync()
        {
            var owner = Owner.Subject;
            var json = await Db.Database.SqlQuery<string>($"""
                SELECT jsonb_build_object(
                  'chats',(SELECT jsonb_agg(to_jsonb(c) ORDER BY c.id) FROM tavern_conversations c WHERE owner_subject={owner}),
                  'messages',(SELECT jsonb_agg(to_jsonb(m) ORDER BY conversation_id,id) FROM tavern_messages m WHERE owner_subject={owner}),
                  'bindings',(SELECT jsonb_agg(to_jsonb(b) ORDER BY scope,target_id) FROM tavern_worldbook_bindings b WHERE owner_subject={owner}),
                  'timed',(SELECT jsonb_agg(to_jsonb(w) ORDER BY conversation_id) FROM tavern_world_timed_states w WHERE owner_subject={owner}),
                  'audit',(SELECT jsonb_agg(to_jsonb(a) ORDER BY id) FROM audit_events a WHERE actor_subject={owner})
                )::text AS "Value"
                """).SingleAsync();
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
        public async ValueTask DisposeAsync() { previews.Dispose(); await Db.DisposeAsync(); }
    }

    private sealed class ConversationQueryGate(Action action) : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("tavern_conversations", StringComparison.OrdinalIgnoreCase))
            { Armed = false; action(); }
            return ValueTask.FromResult(result);
        }
    }
}
