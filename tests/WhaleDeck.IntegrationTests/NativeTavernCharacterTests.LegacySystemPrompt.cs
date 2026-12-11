using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task LegacyInstructMigrationPersistsAnIndependentPrivatePresetWithoutActivatingOrChangingItsSource()
    {
        await using var fixture = await LegacySystemMigrationFixture.CreateAsync();
        var token = CancellationToken.None; var saved = await fixture.Settings.ReadAsync(fixture.Owner, token);
        var active = Guid.NewGuid();
        saved = await fixture.Settings.SaveAsync(fixture.Owner, new(saved.Version, saved.Draft with
        {
            SystemPrompt = new() { Content = "ACTIVE", PostHistory = "ACTIVE POST" }, SystemPromptEnabled = true,
            SystemPromptPresetId = active, SystemPromptPresets = [new(active, "Active", new() { Content = "ACTIVE", PostHistory = "ACTIVE POST" })],
            InstructPresetId = fixture.SourceId
        }), token);
        var before = JsonSerializer.Serialize(saved.Draft); var id = Guid.NewGuid();
        var result = await fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId,
            new(saved.Version, id, "Migrated"), token);
        Assert.Equal(saved.Version + 1, result.Version);
        Assert.Equal(before, JsonSerializer.Serialize(result.Draft with { SystemPromptPresets = saved.Draft.SystemPromptPresets }));
        var imported = result.Draft.SystemPromptPresets.Single(item => item.Id == id);
        Assert.Equal("MIGRATE\r\n{{char}} {{original}} 🤍", imported.Definition.Content);
        Assert.Equal("", imported.Definition.PostHistory);
        Assert.Equal(fixture.Source, Assert.Single(result.Draft.InstructPresets).Source);
        await using var reopened = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options);
        var persisted = await new TavernTemplateRepository(reopened).ReadAsync(fixture.Owner.Subject, token);
        Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(persisted));
        using var exported = JsonDocument.Parse(await fixture.Settings.ExportAsync(fixture.Owner, "sysprompt", id, result.Version, token));
        Assert.Equal(imported.Definition.Content, exported.RootElement.GetProperty("content").GetString());
        using var original = JsonDocument.Parse(await fixture.Settings.ExportAsync(fixture.Owner, "instruct", fixture.SourceId, result.Version, token));
        Assert.Equal("900719925474099312345", original.RootElement.GetProperty("vendor").GetProperty("n").GetRawText());
        Assert.Equal(imported.Definition.Content, original.RootElement.GetProperty("system_prompt").GetString());
        var peer = Actor("legacy-peer-" + Guid.NewGuid().ToString("N"));
        Assert.Empty((await fixture.Settings.ReadAsync(peer, token)).Draft.SystemPromptPresets);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Settings.MigrateSystemPromptAsync(peer, fixture.SourceId,
            new(0, Guid.NewGuid(), "Peer"), token));
        Assert.Equal(0, (await fixture.Settings.ReadAsync(peer, token)).Version);
    }

    [NativeTavernPostgresFact]
    public async Task LegacyInstructMigrationRejectsRevocationConflictsCapacityAndLateCancellationWithoutPartialWrites()
    {
        await using var fixture = await LegacySystemMigrationFixture.CreateAsync(); var token = CancellationToken.None;
        var command = new MigrateTavernInstructSystemPrompt(1, Guid.NewGuid(), "Migrated");
        var before = await fixture.SnapshotAsync();
        foreach (var session in new[] { false, true })
        {
            fixture.Interrupt = () => { if (session) fixture.Sessions.RevokedSubject = fixture.Owner.Subject; else fixture.Directory.RevokedSubject = fixture.Owner.Subject; };
            fixture.Gate.Armed = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command, token));
            Assert.False(fixture.Gate.Armed); fixture.Directory.RevokedSubject = null; fixture.Sessions.RevokedSubject = null;
            Assert.Equal(before, await fixture.SnapshotAsync());
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { ExpectedVersion = 0 }, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { Id = fixture.SourceId }, token));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { ExpectedVersion = long.MaxValue }, token));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { Name = "" }, token));
        Assert.Equal(before, await fixture.SnapshotAsync());
        var saved = await fixture.Settings.ReadAsync(fixture.Owner, token);
        using var cancel = new CancellationTokenSource(); var authorized = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TavernTemplateRepository(fixture.Db).SaveAsync(fixture.Owner,
            new(1, saved.Draft with { SystemPromptPresets = [TavernTemplateSettingsService.ExtractLegacySystemPrompt(saved.Draft.InstructPresets[0], command.Id, command.Name)] }),
            DateTimeOffset.UtcNow, _ => { authorized = true; cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        Assert.True(authorized); Assert.Equal(before, await fixture.SnapshotAsync());
        saved = await fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command, token);
        before = await fixture.SnapshotAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { ExpectedVersion = 2, Id = Guid.NewGuid() }, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId, command with { ExpectedVersion = 2 }, token));
        Assert.Equal(before, await fixture.SnapshotAsync());
        saved = await fixture.Settings.SaveAsync(fixture.Owner, new(2, saved.Draft with
        {
            SystemPromptPresets = Enumerable.Range(0, 63).Select(i => new TavernSystemPromptPreset(Guid.NewGuid(), "Preset " + i, new())).ToArray()
        }), token);
        before = await fixture.SnapshotAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Settings.MigrateSystemPromptAsync(fixture.Owner, fixture.SourceId,
            command with { ExpectedVersion = saved.Version, Id = Guid.NewGuid() }, token));
        Assert.Equal(before, await fixture.SnapshotAsync());
    }

    private sealed class LegacySystemMigrationFixture : IAsyncDisposable
    {
        internal PlatformDbContext Db { get; }
        internal TavernTemplateSettingsService Settings { get; }
        internal Directory Directory { get; } = new();
        internal Sessions Sessions { get; } = new();
        internal WhaleDeck.Application.Models.TerminalActor Owner { get; } = Actor("legacy-migration-" + Guid.NewGuid().ToString("N"));
        internal Guid SourceId { get; } = Guid.NewGuid();
        internal string Source { get; } = """{"name":"Legacy","input_sequence":"I","system_prompt":"MIGRATE\r\n{{char}} {{original}} 🤍","vendor":{"n":900719925474099312345}}""";
        internal ConversationCommitGate Gate { get; }
        internal Action Interrupt { get; set; } = () => { };
        private readonly TavernCardImportPreviews previews = new(TimeProvider.System);
        private LegacySystemMigrationFixture()
        {
            Gate = new(() => Interrupt());
            Db = new(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection(), pg => pg.EnableRetryOnFailure(3)).AddInterceptors(Gate).Options);
            var access = new TavernCharacters(new(UseGroup.ToString("D")), Directory, Sessions, new TavernCharacterRepository(Db), TimeProvider.System, previews);
            Settings = new(access, new TavernTemplateRepository(Db), new TavernStorySyntaxParser(), TimeProvider.System);
        }
        internal static async Task<LegacySystemMigrationFixture> CreateAsync()
        {
            var fixture = new LegacySystemMigrationFixture();
            try
            {
                await fixture.Db.Database.MigrateAsync();
                await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(fixture.Source));
                await fixture.Settings.ImportAsync(fixture.Owner, "instruct", fixture.SourceId, 0, false, stream, CancellationToken.None);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        internal async Task<string> SnapshotAsync() => await Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object('settings',(SELECT to_jsonb(s) FROM tavern_template_settings s WHERE owner_subject={Owner.Subject}),
              'audit',(SELECT jsonb_agg(to_jsonb(a) ORDER BY id) FROM audit_events a WHERE actor_subject={Owner.Subject}))::text AS "Value"
            """).SingleAsync();
        public async ValueTask DisposeAsync() { previews.Dispose(); await Db.DisposeAsync(); }
    }
}
