using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static readonly Guid UseGroup = Guid.Parse("640f2c03-2f77-47bd-a7f2-5349f00bedbb");
    private static readonly Guid TransferGroup = Guid.Parse("4d5d948f-e36b-4297-97c7-754972d455d9");

    [NativeTavernPostgresFact]
    public async Task MigratesAndPersistsPrivateCharactersWithVersionedWritesAndContentFreeAudit()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        var identities = new Directory();
        var sessions = new Sessions();
        var policy = new TavernAccessPolicy(UseGroup.ToString("D"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var application = new TavernCharacters(policy, identities, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
        var owner = Actor("tavern-a");
        var other = Actor("tavern-b");
        var denied = Actor("tavern-c");
        var draft = new TavernCharacterDraft("角色 100%_甲", "私有正文", "冷静", "一间茶馆",
            "你好", ["早上好", "请坐"], "你：请问？\n角色：你好。");
        var id = Guid.NewGuid();
        Assert.False(await application.CanUseAsync(denied, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => application.SaveAsync(denied, id, new(0, draft), token));
        await Assert.ThrowsAsync<ArgumentException>(() => application.SaveAsync(owner, id, new(0, draft with { Name = "\0" }), token));
        var created = await application.SaveAsync(owner, id, new(0, draft), token);
        Assert.Equal(1L, created.Version);
        Assert.Equal(draft.AlternateGreetings, created.Draft.AlternateGreetings);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => application.GetAsync(other, id, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => application.CopyAsync(other, id, new(Guid.NewGuid(), 1, "跨用户复制"), token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => application.SaveAsync(other, id, new(1, draft), token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => application.DeleteAsync(other, id, 1, token));

        await using var secondConnection = new PlatformDbContext(options);
        var reopened = new TavernCharacters(policy, identities, sessions,
            new TavernCharacterRepository(secondConnection), TimeProvider.System, previews);
        Assert.Equal(draft.ExampleDialogue, (await reopened.GetAsync(owner, id, token)).Draft.ExampleDialogue);
        await reopened.SaveAsync(owner, Guid.NewGuid(), new(0, draft with { Name = "角色 100XZ甲" }), token);
        Assert.Equal(id, Assert.Single((await reopened.ListAsync(owner, new(Search: "%_", Take: 10), token)).Items).Id);
        Assert.Empty((await reopened.ListAsync(other, new(Take: 10), token)).Items);
        var updated = await reopened.SaveAsync(owner, id, new(1, draft with { Name = "重命名角色" }), token);
        Assert.Equal(2L, updated.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SaveAsync(owner, id, new(1, draft), token));
        var copyId = Guid.NewGuid();
        var copy = await reopened.CopyAsync(owner, id, new(copyId, 2, "独立副本"), token);
        Assert.Equal(1L, copy.Version);
        Assert.Equal(draft.Description, copy.Draft.Description);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.CopyAsync(owner, id, new(Guid.NewGuid(), 1, "旧内容"), token));

        identities.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reopened.GetAsync(owner, id, token));
        identities.RevokedSubject = null;
        sessions.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reopened.DeleteAsync(owner, id, 2, token));
        sessions.RevokedSubject = null;
        await reopened.DeleteAsync(owner, id, 2, token);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => reopened.GetAsync(owner, id, token));
        Assert.Equal("独立副本", (await reopened.GetAsync(owner, copyId, token)).Draft.Name);
        Assert.True(await reopened.CanUseAsync(owner, token));
        Assert.Equal("", await secondConnection.Database.SqlQuery<string>(
            $"SELECT description AS \"Value\" FROM tavern_characters WHERE owner_subject={owner.Subject} AND id={id} AND deleted").SingleAsync(token));
        var audit = await secondConnection.AuditEvents.AsNoTracking().Where(row => row.TargetId == id.ToString("D"))
            .OrderBy(row => row.OccurredAtUtc).ToArrayAsync(token);
        Assert.Equal(["tavern.character.create", "tavern.character.edit", "tavern.character.delete"],
            audit.Select(row => row.Action));
        Assert.All(audit, row => { Assert.Equal(owner.Subject, row.ActorSubject); Assert.Null(row.DetailJson); });
        await using var afterDeletion = new PlatformDbContext(options);
        var verified = new TavernCharacters(policy, identities, sessions,
            new TavernCharacterRepository(afterDeletion), TimeProvider.System, previews);
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => verified.SaveAsync(owner, id, new(0, draft), token));
        Assert.Equal("TAVERN_CHARACTER_ID_ALREADY_USED", conflict.Message);
    }

    private static TerminalActor Actor(string subject) => new(subject, null, [], new string('A', 64), "tavern-native-test", null);

    private static string Connection()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(NativeTavernPostgresFactAttribute.Connection));
        if (connection.Host is null || !connection.Host.StartsWith("/var/tmp/wdtavern.", StringComparison.Ordinal) ||
            connection.Database is null || !DatabaseName().IsMatch(connection.Database))
            throw new InvalidOperationException("Tavern tests require a disposable local database and Unix socket.");
        return connection.ConnectionString;
    }

    [GeneratedRegex("^wdv_tavern_[a-f0-9]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatabaseName();

    private sealed class Directory : IPrivilegedIdentityDirectory
    {
        public string? RevokedSubject { get; set; }
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken cancellationToken)
        {
            string[] groups = subject == "tavern-c" || subject == RevokedSubject ? [] :
                subject is "tavern-http-owner" or "tavern-http-transfer-peer"
                    ? [UseGroup.ToString("D"), TransferGroup.ToString("D")] : [UseGroup.ToString("D")];
            return Task.FromResult(new CurrentUserDto(subject, name, groups, subject == "tavern-c", DateTimeOffset.UtcNow.AddMinutes(2)));
        }
    }

    private sealed class Sessions : ILoginSessionRegistry
    {
        public string? RevokedSubject { get; set; }
        public Task<bool> IsActiveAsync(string subject, string loginBinding, CancellationToken cancellationToken) =>
            Task.FromResult(subject != RevokedSubject);
    }
}

public sealed class NativeTavernPostgresFactAttribute : FactAttribute
{
    internal const string Connection = "WHALEDECK_NATIVE_TAVERN_CONNECTION";

    public NativeTavernPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Connection)))
            Skip = "Requires an isolated PostgreSQL Tavern database.";
    }
}
