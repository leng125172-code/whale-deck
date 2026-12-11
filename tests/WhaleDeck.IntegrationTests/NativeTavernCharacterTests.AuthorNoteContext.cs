using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task AuthorNoteContextUsesCompleteNondeletedUserCountAndOneRepeatableReadAcrossConcurrentChanges()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("note-snapshot-" + Guid.NewGuid().ToString("N")); var peer = Actor("note-peer-" + Guid.NewGuid().ToString("N"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var notes = new TavernAuthorNotes(access, new TavernAuthorNoteRepository(db), TimeProvider.System);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var role = Guid.NewGuid();
        await access.SaveAsync(owner, role, new(0, new("Count role", "", "", "", "", [], "")), token);
        await notes.SaveAsync(owner, new(0, new("DEFAULT_MUST_NOT_REPLACE_ARCHIVE"), true), token);
        const string archive = """
            {"chat_metadata":{"note_prompt":"CHAT {{user}}","note_interval":3,"note_depth":0,"note_role":1}}
            {"is_user":true,"mes":"visible"}
            {"is_user":true,"mes":"excluded system","is_system":true,"extra":{"isSmallSys":true}}
            {"is_user":true,"mes":"included system","is_system":true}
            {"is_user":true,"mes":"deleted user"}
            {"is_user":false,"mes":"character"}
            """;
        await using var input = new MemoryStream(Encoding.UTF8.GetBytes(archive));
        var chat = await chats.ImportJsonlAsync(owner, Guid.NewGuid(), role, input, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_messages SET deleted=true,text='' WHERE owner_subject={owner.Subject} AND conversation_id={chat.Id} AND text='deleted user'", token);
        var initial = (await new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token))!;
        Assert.Equal(new(1, new("CHAT {{user}}", 3, 1, 0, 1), true, 3), initial.AuthorNote);
        Assert.Equal(2, initial.Messages.Count(message => message.Speaker == "user")); Assert.Equal(1, initial.ExcludedMessages);
        Assert.True(TavernAuthorNoteComposition.BeforeWorldInfo(initial, token).ShouldAddWorldInfo);
        Assert.Null(await new TavernConversationRepository(db).ReadContextAsync(peer.Subject, chat.Id, chat.Version, token));
        var gate = new AuthorNoteContextReadGate();
        var readerOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options;
        await using var reader = new PlatformDbContext(readerOptions);
        var reading = new TavernConversationRepository(reader).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await notes.SaveAsync(owner, new(1, new("LATER_DEFAULT"), false), token);
            var changed = await notes.SaveChatAsync(owner, chat.Id, new(chat.Version, new("LATER_NOTE")), token);
            await new TavernConversationRepository(db).AppendAsync(owner, chat.Id, Guid.NewGuid(), changed.ConversationVersion, "new user", DateTimeOffset.UtcNow, static _ => Task.CompletedTask, token);
            gate.Continue.TrySetResult();
            var frozen = (await reading)!;
            Assert.Equal(initial.AuthorNote, frozen.AuthorNote); Assert.Equal(initial.Conversation.Version, frozen.Conversation.Version);
            Assert.Equal(initial.Messages, frozen.Messages);
        }
        finally { gate.Continue.TrySetResult(); await reading; }
        var current = (await new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version + 2, token))!;
        Assert.Equal(new(2, new("LATER_NOTE"), false, 4), current.AuthorNote);
        Assert.NotEqual(TavernWorldTimedActivation.Fingerprint(initial, token), TavernWorldTimedActivation.Fingerprint(current, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token));
    }

    [NativeTavernPostgresFact]
    public async Task AuthorNoteContextRejectsOversizedHeadersBeforeTheyAreTransportedAndCanRecover()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var actor = Actor("note-context-limit-" + Guid.NewGuid().ToString("N"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var role = Guid.NewGuid();
        await access.SaveAsync(actor, role, new(0, new("Bounded note", "", "", "", "", [], "")), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var chat = await chats.CreateAsync(actor, Guid.NewGuid(), new(role, "bounded context"), token);
        var header = "{\"chat_metadata\":{\"vendor\":\"" + new string('x', TavernContext.MaximumBytes) + "\"}}";
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_conversations SET header_json=CAST({header} AS jsonb) WHERE owner_subject={actor.Subject} AND id={chat.Id}", token);
        var observer = new AuthorNoteHeaderBudgetObserver();
        await using var bounded = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(observer).Options);
        var repository = new TavernConversationRepository(bounded);
        Assert.Equal("TAVERN_CONTEXT_LIMIT", (await Assert.ThrowsAsync<ArgumentException>(() => repository.ReadContextAsync(actor.Subject, chat.Id, chat.Version, token))).Message);
        Assert.Equal(1, observer.Commands); Assert.Contains("octet_length", observer.LastCommand, StringComparison.Ordinal);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_conversations SET header_json=NULL WHERE owner_subject={actor.Subject} AND id={chat.Id}", token);
        Assert.Equal(new(0, new(), false, 0), (await repository.ReadContextAsync(actor.Subject, chat.Id, chat.Version, token))!.AuthorNote);
    }

    [NativeTavernPostgresFact]
    public async Task AuthorNoteContextPlacesAllRolesAndPositionsHandlesContinuationAndPreservesHistoryWhilePersonaFollowsFrequency()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var actor = Actor("note-placement-" + Guid.NewGuid().ToString("N"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var role = Guid.NewGuid();
        await access.SaveAsync(actor, role, new(0, new("Placement", "description", "personality", "scenario", "greeting", [], "")), token);
        var repository = new TavernConversationRepository(db);
        var chats = new TavernConversations(access, repository, TimeProvider.System);
        var notes = new TavernAuthorNotes(access, new TavernAuthorNoteRepository(db), TimeProvider.System);
        var context = new TavernContext(access, repository, new TavernTextTokenizer(), new(TimeProvider.System, new TavernTimeFormatterFactory()));
        var chat = await chats.CreateAsync(actor, Guid.NewGuid(), new(role, "placement"), token);
        chat = await chats.AppendAsync(actor, chat.Id, new(Guid.NewGuid(), chat.Version, "literal {{char}}"), token);
        async Task<TavernContextInspection> Inspect(string mode = "normal") =>
            await context.InspectAsync(actor, chat.Id, chat.Version, null, 8192, mode, token);
        foreach (var position in new[] { 0, 1, 2 }) foreach (var noteRole in new[] { 0, 1, 2 })
        {
            var saved = await notes.SaveChatAsync(actor, chat.Id, new(chat.Version, new("PLACED {{char}}", 1, position, 0, noteRole)), token);
            chat = chat with { Version = saved.ConversationVersion };
            var result = await Inspect();
            var note = Assert.Single(result.Items, item => item.Kind == "author-note");
            Assert.Equal("PLACED Placement", note.Content); Assert.Equal(noteRole == 0 ? "system" : noteRole == 1 ? "user" : "assistant", note.Role);
            Assert.Equal(1, result.AuthorNote!.UserMessages); Assert.Equal(0, result.AuthorNote.MessagesUntilInsertion);
            var items = result.Items.ToList(); var scenario = items.FindIndex(item => item.Kind == "character.scenario");
            if (position == 0) Assert.Equal(scenario + 1, items.IndexOf(note));
            if (position == 2) Assert.Equal(scenario - 1, items.IndexOf(note));
            if (position == 1)
            {
                Assert.Same(note, result.Items[^1]);
                var continuation = await Inspect("continue");
                Assert.Equal("literal {{char}}", continuation.Items[^1].Content);
                Assert.Equal("author-note", continuation.Items[^2].Kind);
            }
            Assert.Contains(result.Items, item => item.Kind == "history" && item.Content == "literal {{char}}");
        }
        var person = new TavernPersona(Guid.NewGuid(), "User", "", "PERSONA {{char}}", "top-author-note", 0, "system");
        var personas = new TavernPersonas(access, new TavernPersonaRepository(db), TimeProvider.System);
        var settings = await personas.SaveAsync(actor, new(0, new([person], person.Id, person.Id)), token);
        var changed = await notes.SaveChatAsync(actor, chat.Id, new(chat.Version, new("NOTE", 2, 1, 0)), token);
        chat = chat with { Version = changed.ConversationVersion };
        var notDue = await Inspect(); Assert.DoesNotContain(notDue.Items, item => item.Kind == "author-note");
        Assert.Equal(1, notDue.AuthorNote!.MessagesUntilInsertion);
        chat = await chats.AppendAsync(actor, chat.Id, new(Guid.NewGuid(), chat.Version, "second literal", new(person.Id, settings.Version)), token);
        var before = await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token);
        Assert.Equal("PERSONA Placement\nNOTE", Assert.Single((await Inspect()).Items, item => item.Kind == "author-note").Content);
        await personas.SaveAsync(actor, new(settings.Version, new([person with { Position = "bottom-author-note" }], person.Id, person.Id)), token);
        Assert.Equal("NOTE\nPERSONA Placement", Assert.Single((await Inspect()).Items, item => item.Kind == "author-note").Content);
        Assert.Equal(before, await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token));
    }

    private sealed class AuthorNoteHeaderBudgetObserver : DbCommandInterceptor
    {
        public int Commands { get; private set; }
        public string LastCommand { get; private set; } = "";
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands++; LastCommand = command.CommandText;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class AuthorNoteContextReadGate : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int entered;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("tavern_author_note_settings", StringComparison.Ordinal) && Interlocked.Exchange(ref entered, 1) == 0)
            {
                Entered.TrySetResult();
                await Continue.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
