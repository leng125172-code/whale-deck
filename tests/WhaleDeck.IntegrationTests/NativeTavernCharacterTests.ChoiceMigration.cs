using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task ChoiceOriginMigrationBackfillsNestedBranchesAndKeepsHeadersAndTranscripts()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var owner = Actor("choice-migration-" + Guid.NewGuid().ToString("N")); var now = DateTimeOffset.UtcNow;
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var characters = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var role = Guid.NewGuid(); var root = Guid.NewGuid(); var branch = Guid.NewGuid(); var nested = Guid.NewGuid();
        await characters.SaveAsync(owner, role, new(0, new("choice migration", "", "", "", "seed", [], "")), token);
        var repository = new TavernConversationRepository(db);
        await repository.CreateAsync(owner, root, role, "root", now, static _ => Task.CompletedTask, token);
        var message = Assert.Single((await repository.ReadAsync(owner.Subject, root, null, null, token))!.Messages);
        await repository.CreateBranchAsync(owner, branch, new(root, message.Id, "branch"), 1, "branch", now, static _ => Task.CompletedTask, token);
        var branchMessage = Assert.Single((await repository.ReadAsync(owner.Subject, branch, null, null, token))!.Messages);
        await repository.CreateBranchAsync(owner, nested, new(branch, branchMessage.Id, "checkpoint"), 1, "nested", now, static _ => Task.CompletedTask, token);
        await repository.DeleteAsync(owner, root, 1, now, static _ => Task.CompletedTask, token);
        var before = (await repository.ReadContextAsync(owner.Subject, nested, 1, token))!;
        Assert.Equal(TavernChoiceMacros.ResolveSeed(root, null), before.ChoiceSeed);
        var migrations = db.Database.GetMigrations().ToArray(); var index = Array.FindIndex(migrations, value => value.EndsWith("TavernChoiceMacroOrigins", StringComparison.Ordinal));
        Assert.True(index > 0);
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1], token);
        var headers = await db.Database.SqlQuery<string>($"SELECT coalesce(header_json::text,'null') AS \"Value\" FROM tavern_conversations WHERE owner_subject={owner.Subject} ORDER BY id").ToArrayAsync(token);
        var messages = await db.Database.SqlQuery<string>($"SELECT text AS \"Value\" FROM tavern_messages WHERE owner_subject={owner.Subject} ORDER BY conversation_id, position").ToArrayAsync(token);
        await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(headers, await db.Database.SqlQuery<string>($"SELECT coalesce(header_json::text,'null') AS \"Value\" FROM tavern_conversations WHERE owner_subject={owner.Subject} ORDER BY id").ToArrayAsync(token));
        Assert.Equal(messages, await db.Database.SqlQuery<string>($"SELECT text AS \"Value\" FROM tavern_messages WHERE owner_subject={owner.Subject} ORDER BY conversation_id, position").ToArrayAsync(token));
        var origins = await db.Database.SqlQuery<Guid>($"SELECT macro_origin_id AS \"Value\" FROM tavern_conversations WHERE owner_subject={owner.Subject}").ToArrayAsync(token);
        Assert.Equal(3, origins.Length); Assert.All(origins, value => Assert.Equal(root, value));
        Assert.Equal(before.ChoiceSeed, (await repository.ReadContextAsync(owner.Subject, nested, 1, token))!.ChoiceSeed);
        Assert.Equal("seed", Assert.Single((await repository.ReadAsync(owner.Subject, nested, null, null, token))!.Messages).Text);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_conversations SET macro_origin_id='00000000-0000-0000-0000-000000000000'::uuid WHERE owner_subject={owner.Subject}", token));
    }
}
