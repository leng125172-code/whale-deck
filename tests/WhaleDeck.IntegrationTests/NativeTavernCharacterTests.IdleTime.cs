using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static readonly string[] IdleUnfinishedSwipes = ["other"];

    [NativeTavernPostgresFact]
    public async Task IdleHistoryReadsCanonicalPrivateTimestampAcrossExcludedSystemAndUnfinishedRows()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var actor = Actor("idle-history-" + Guid.NewGuid().ToString("N"));
        var character = await CreateIdleCharacter(db, actor);
        var repository = new TavernConversationRepository(db);
        var created = DateTimeOffset.Parse("2025-03-09T06:30:00Z", CultureInfo.InvariantCulture);
        using var formatter = new TavernTimeFormatterFactory().Create(new(created.AddHours(4), "America/New_York", "en"), token);
        string?[] dates = [null, "null", "false", "0", "\"\"", "1741498200000", "\"1741498200000\"",
            "\"2025-03-09T06:30:00Z\"", "\"2025-3-9@6h30m0s4ms\"", "\"March 9, 2025 6:30AM\"",
            "\"bad-date\"", "[]", "[1741498200000]", "[[\"1741498200000\"]]", "{}", "{\"toString\":1}"];
        foreach (var date in dates)
        foreach (var userTail in new[] { false, true })
        {
            var selected = new JsonObject
            {
                ["is_user"] = true, ["mes"] = "excluded-selected-user",
                ["extra"] = new JsonObject { ["isSmallSys"] = true }
            };
            if (date is not null) selected["send_date"] = JsonNode.Parse(date);
            var rows = new[]
            {
                "{\"is_user\":true,\"mes\":\"older-user\",\"send_date\":\"2000-01-01T00:00:00Z\"}",
                "{\"is_user\":false,\"mes\":\"system\",\"is_system\":{}}",
                selected.ToJsonString(),
                "{\"is_user\":true,\"mes\":\"system-user\",\"is_system\":[],\"send_date\":\"ignore-this\"}",
                JsonSerializer.Serialize(new { is_user = userTail, mes = "unfinished-tail", swipes = IdleUnfinishedSwipes, swipe_id = 1 }),
                "{\"is_user\":true,\"mes\":\"trailing-system\",\"is_system\":true}"
            };
            var id = Guid.NewGuid();
            var archive = await Parse("{\"chat_metadata\":{}}\n" + string.Join('\n', rows) + "\n");
            await repository.ImportJsonlAsync(actor, id, character, archive, created, static _ => Task.CompletedTask, token);
            var detail = (await repository.ReadAsync(actor.Subject, id, null, null, token))!;
            var before = await repository.ExportJsonlAsync(actor.Subject, id, 1, token);
            var audit = await db.AuditEvents.CountAsync(token);
            var source = (await repository.ReadContextAsync(actor.Subject, id, 1, token))!;
            Assert.Equal(detail.Messages[2].Id, source.IdleTime!.MessageId);
            Assert.DoesNotContain(source.Messages, item => item.Id == source.IdleTime.MessageId);
            using var exported = JsonDocument.Parse(Encoding.UTF8.GetString(before).Split('\n')[3]);
            var expectedDate = exported.RootElement.GetProperty("send_date").GetRawText();
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expectedDate), JsonNode.Parse(source.IdleTime.SendDateJson!)));
            var expected = TavernIdleTimeMacro.Resolve([new(true, SendDateJson: expectedDate), new(false)], formatter, token);
            Assert.Equal(expected, TavernIdleTimeMacro.Resolve(source.IdleTime, formatter, token));
            Assert.Equal(before, await repository.ExportJsonlAsync(actor.Subject, id, 1, token));
            Assert.Equal(audit, await db.AuditEvents.CountAsync(token));
            Assert.Null(await repository.ReadContextAsync("different-owner", id, 1, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ReadContextAsync(actor.Subject, id, 2, token));
            var imported = Guid.NewGuid();
            await repository.ImportJsonlAsync(actor, imported, character, await Parse(Encoding.UTF8.GetString(before)), created.AddDays(1), static _ => Task.CompletedTask, token);
            var roundTrip = (await repository.ReadContextAsync(actor.Subject, imported, 1, token))!;
            Assert.NotEqual(source.IdleTime.MessageId, roundTrip.IdleTime!.MessageId);
            Assert.Equal(expected, TavernIdleTimeMacro.Resolve(roundTrip.IdleTime, formatter, token));
        }
        var empty = Guid.NewGuid();
        await repository.ImportJsonlAsync(actor, empty, character, await Parse("{\"chat_metadata\":{}}\n{\"is_user\":true,\"mes\":\"only-user\"}\n"), created, static _ => Task.CompletedTask, token);
        Assert.Equal(TavernIdleTimeSnapshot.Empty, (await repository.ReadContextAsync(actor.Subject, empty, 1, token))!.IdleTime);

        async Task<TavernChatArchive> Parse(string json)
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return await TavernChatJsonl.ReadAsync(stream, created, token);
        }
    }

    [NativeTavernPostgresFact]
    public async Task IdleHistoryKeepsRepeatableReadAcrossRealCopyAndBoundsOnlySelectedMetadata()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var actor = Actor("idle-race-" + Guid.NewGuid().ToString("N"));
        var character = await CreateIdleCharacter(db, actor);
        var repository = new TavernConversationRepository(db);
        var id = Guid.NewGuid(); var first = Guid.NewGuid(); var last = Guid.NewGuid(); var copy = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2025-01-01T00:00:00Z", CultureInfo.InvariantCulture);
        await repository.CreateAsync(actor, id, character, "local history", now, static _ => Task.CompletedTask, token);
        await repository.AppendAsync(actor, id, first, 1, "first", now.AddHours(1), static _ => Task.CompletedTask, token);
        await repository.AppendAsync(actor, id, last, 2, "last", now.AddHours(2), static _ => Task.CompletedTask, token);
        var gate = new IdleTimeReadGate(async () =>
        {
            await using var writer = new PlatformDbContext(options);
            await new TavernConversationRepository(writer).CopyAsync(actor, id, first, copy, 3, now.AddHours(3), static _ => Task.CompletedTask, token);
        });
        await using var reader = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(Connection()).AddInterceptors(gate).Options);
        var original = (await new TavernConversationRepository(reader).ReadContextAsync(actor.Subject, id, 3, token))!;
        Assert.True(gate.Executed);
        Assert.Equal(3, original.Conversation.Version);
        Assert.Equal(first, original.IdleTime!.MessageId);
        Assert.Equal(now.AddHours(1).ToString("O", CultureInfo.InvariantCulture), JsonSerializer.Deserialize<string>(original.IdleTime.SendDateJson!));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ReadContextAsync(actor.Subject, id, 3, token));
        var current = (await repository.ReadContextAsync(actor.Subject, id, 4, token))!;
        Assert.Equal(copy, current.IdleTime!.MessageId);
        Assert.Equal(now.AddHours(3).ToString("O", CultureInfo.InvariantCulture), JsonSerializer.Deserialize<string>(current.IdleTime.SendDateJson!));
        var branch = Guid.NewGuid();
        await repository.CreateBranchAsync(actor, branch, new(id, last, "branch"), 4, "branch", now.AddDays(1), static _ => Task.CompletedTask, token);
        var branched = (await repository.ReadContextAsync(actor.Subject, branch, 1, token))!;
        Assert.Equal(current.IdleTime.SendDateJson, branched.IdleTime!.SendDateJson);
        // Simulate large retained legacy metadata directly in this disposable DB.
        // It is not an application import and must never be fetched for other rows.
        var oversized = TavernContext.MaximumBytes + 1;
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_messages SET source_json=jsonb_build_object('send_date',repeat('x',{oversized})) WHERE owner_subject={actor.Subject} AND conversation_id={id} AND id={first}", token);
        Assert.Equal(current.IdleTime, (await repository.ReadContextAsync(actor.Subject, id, 4, token))!.IdleTime);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_messages SET source_json=jsonb_build_object('send_date',repeat('界',{oversized / 3})) WHERE owner_subject={actor.Subject} AND conversation_id={id} AND id={copy}", token);
        Assert.Equal("TAVERN_CONTEXT_LIMIT", (await Assert.ThrowsAsync<ArgumentException>(() => repository.ReadContextAsync(actor.Subject, id, 4, token))).Message);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_messages SET source_json=NULL WHERE owner_subject={actor.Subject} AND conversation_id={id} AND id={copy}", token);
        Assert.Equal(current.IdleTime, (await repository.ReadContextAsync(actor.Subject, id, 4, token))!.IdleTime);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ReadContextAsync(actor.Subject, id, 4, cancelled.Token));
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private static async Task<Guid> CreateIdleCharacter(PlatformDbContext db, Application.Models.TerminalActor actor)
    {
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var application = new TavernCharacters(new TavernAccessPolicy(UseGroup.ToString("D")), new Directory(), new Sessions(),
            new TavernCharacterRepository(db), TimeProvider.System, previews);
        var id = Guid.NewGuid();
        await application.SaveAsync(actor, id, new(0, new("idle history", "", "", "", "greeting", [], "")), CancellationToken.None);
        return id;
    }

    private sealed class IdleTimeReadGate(Func<Task> write) : DbCommandInterceptor
    {
        public bool Executed { get; private set; }
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Executed && command.CommandText.Contains("AS \"Oversized\"", StringComparison.Ordinal))
            {
                Executed = true;
                await write();
            }
            return result;
        }
    }
}
