using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Ai;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task AiProviderMigrationDowngradesAndReupgradesWithoutChangingExistingTavernCharacters()
    {
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options);
        await db.Database.MigrateAsync(); var actor = Actor("ai-migration-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        await new TavernCharacterRepository(db).CreateAsync(actor, role, new("Preserved AI migration role", "", "", "", "", [], ""),
            DateTimeOffset.UtcNow, "create", CancellationToken.None);
        var migrator = db.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("20261211021552_TavernTemplateSettings");
            Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM information_schema.tables WHERE table_schema='public' AND table_name LIKE 'ai_provider%'").SingleAsync());
            Assert.Equal("Preserved AI migration role", await db.Database.SqlQuery<string>($"SELECT name AS \"Value\" FROM tavern_characters WHERE owner_subject={actor.Subject} AND id={role}").SingleAsync());
        }
        finally { await migrator.MigrateAsync(); }
        Assert.Equal(6, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM information_schema.tables WHERE table_schema='public' AND table_name LIKE 'ai_provider%'").SingleAsync());
        Assert.Equal("Preserved AI migration role", await db.Database.SqlQuery<string>($"SELECT name AS \"Value\" FROM tavern_characters WHERE owner_subject={actor.Subject} AND id={role}").SingleAsync());
    }
    [NativeTavernPostgresFact]
    public async Task AiProvidersPersistPrivateForeignKeysVersionsBindingsAndEncryptedCredentialsWithoutClaimingVerification()
    {
        await using var fixture = await AiRegistryFixture.CreateAsync(); var token = CancellationToken.None;
        var command = AiProviderRegistryTests.Graph(); var saved = await fixture.Service.SaveAsync(fixture.Owner, command, token);
        Assert.Equal(1, saved.Version); Assert.Equal(1, Assert.Single(saved.Models).Version);
        Assert.Equal("manual", saved.Models[0].Source); Assert.Equal("unknown", saved.Models[0].VerificationState);
        Assert.Equal("actual-wire-model", saved.Models[0].Definition.WireModelId);
        const string canary = "SYNTHETIC_AI_PROVIDER_SECRET_001"; var connection = command.Connections[0].Id;
        saved = await fixture.Service.ChangeCredentialAsync(fixture.Owner, connection, new(1, false, new(canary, [])), token);
        Assert.Equal(2, saved.Version); Assert.Equal(2, saved.Connections[0].Version);
        Assert.Equal(1, saved.Providers[0].Version); Assert.Equal(1, saved.Models[0].Version); Assert.Equal("configured", saved.Connections[0].CredentialState);
        var cipher = await fixture.CipherAsync();
        Assert.True(cipher.AsSpan().IndexOf(Encoding.UTF8.GetBytes(canary)) < 0);
        Assert.DoesNotContain(canary, JsonSerializer.Serialize(saved), StringComparison.Ordinal);
        Assert.DoesNotContain(canary, await fixture.SnapshotAsync(), StringComparison.Ordinal);
        await using var reopened = new PlatformDbContext(fixture.Options);
        var restored = await new AiProviderRepository(reopened, new AiCredentialProtector(DataProtectionProvider.Create(fixture.Keys))).ReadAsync(fixture.Owner.Subject, token);
        Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(restored));
        var peer = Actor("ai-provider-peer-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(0, (await fixture.Service.ReadAsync(peer, token)).Version);
        var peerSaved = await fixture.Service.SaveAsync(peer, AiProviderRegistryTests.Graph(), token);
        var foreign = peerSaved.Connections[0].Definition.Id; var owner = fixture.Owner.Subject; var id = Guid.NewGuid(); const string emptyJson = "{}";
        var error = await Assert.ThrowsAsync<PostgresException>(() => fixture.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ai_provider_models(owner_subject,id,connection_id,version,definition_json) VALUES({owner},{id},{foreign},1,CAST({emptyJson} AS jsonb))
            """, token));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        var rename = AiRegistryFixture.Command(saved) with { Providers = [command.Providers[0] with { Name = "Renamed" }] };
        saved = await fixture.Service.SaveAsync(fixture.Owner, rename, token);
        Assert.Equal(3, saved.Version); Assert.Equal(2, saved.Providers[0].Version); Assert.Equal(2, saved.Connections[0].Version);
        Assert.Equal("configured", saved.Connections[0].CredentialState);
        var before = await fixture.SnapshotAsync();
        var empty = new SaveAiProviderRegistry(3, [], [], [], [], [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SaveAsync(fixture.Owner, empty, token));
        Assert.Equal(before, await fixture.SnapshotAsync());
        saved = await fixture.Service.SaveAsync(fixture.Owner, empty with
        {
            ConfirmedRemovedIds = [command.Providers[0].Id, connection, command.Models[0].Id], ConfirmedRemovedPurposes = ["chat"]
        }, token);
        Assert.Equal(4, saved.Version); Assert.Empty(saved.Providers); Assert.Empty(saved.Connections); Assert.Empty(saved.Models); Assert.Empty(saved.Purposes);
        Assert.Equal(0, await fixture.Db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM ai_provider_credentials WHERE owner_subject={owner}").SingleAsync(token));
        Assert.Equal(1, (await fixture.Service.ReadAsync(peer, token)).Version);
    }

    [NativeTavernPostgresFact]
    public async Task AiProvidersRequireSeparateCurrentEditAndLocalGrantsAndRollBackRevocationAndLateCancellation()
    {
        await using var fixture = await AiRegistryFixture.CreateAsync(); var token = CancellationToken.None;
        var command = AiProviderRegistryTests.Graph(); var before = await fixture.SnapshotAsync();
        fixture.Directory.EditAllowed = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.ReadAsync(fixture.Owner, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(fixture.Owner, command, token));
        fixture.Directory.EditAllowed = true; fixture.Directory.LocalAllowed = false;
        var local = command with { Connections = [command.Connections[0] with { Kind = "local-http", BaseUrl = "http://127.0.0.1:23456/v1", Authentication = "none" }] };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(fixture.Owner, local, token));
        Assert.Equal(before, await fixture.SnapshotAsync()); fixture.Directory.LocalAllowed = true;
        foreach (var mode in new[] { "edit", "use", "session" })
        {
            fixture.Interrupt = () => { if (mode == "session") fixture.Sessions.RevokedSubject = fixture.Owner.Subject; else if (mode == "use") fixture.Directory.UseAllowed = false; else fixture.Directory.EditAllowed = false; };
            fixture.Gate.Armed = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(fixture.Owner, command, token));
            Assert.False(fixture.Gate.Armed); fixture.Directory.EditAllowed = true; fixture.Directory.UseAllowed = true; fixture.Sessions.RevokedSubject = null;
            Assert.Equal(before, await fixture.SnapshotAsync());
        }
        fixture.Interrupt = () => { command.Models[0].DeclaredCapabilities[0] = "tools"; };
        fixture.Gate.Armed = true;
        var saved = await fixture.Service.SaveAsync(fixture.Owner, command, token);
        Assert.Equal("tools", command.Models[0].DeclaredCapabilities[0]); Assert.Equal("chat", saved.Models[0].Definition.DeclaredCapabilities[0]);
        before = await fixture.SnapshotAsync();
        using var cancel = new CancellationTokenSource(); var authorized = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AiProviderRepository(fixture.Db, fixture.Protector).SaveAsync(fixture.Owner,
            AiRegistryFixture.Command(saved) with { Providers = [command.Providers[0] with { Name = "Cancelled" }] }, DateTimeOffset.UtcNow,
            _ => { authorized = true; cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        Assert.True(authorized); Assert.Equal(before, await fixture.SnapshotAsync());
    }

    [NativeTavernPostgresFact]
    public async Task AiProvidersRetainOldCredentialsAfterFailedRotationAndRefuseSilentCredentialRetargeting()
    {
        await using var fixture = await AiRegistryFixture.CreateAsync(); var token = CancellationToken.None;
        var saved = await fixture.Service.SaveAsync(fixture.Owner, AiProviderRegistryTests.Graph(), token); var id = saved.Connections[0].Definition.Id;
        saved = await fixture.Service.ChangeCredentialAsync(fixture.Owner, id, new(1, false, new("SYNTHETIC_OLD_KEY", [])), token);
        var before = await fixture.SnapshotAsync(); var cipher = await fixture.CipherAsync();
        fixture.Protector.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ChangeCredentialAsync(fixture.Owner, id, new(2, false, new("SYNTHETIC_NEW_KEY", [])), token));
        fixture.Protector.Fail = false; Assert.Equal(before, await fixture.SnapshotAsync()); Assert.Equal(cipher, await fixture.CipherAsync());
        var changed = AiRegistryFixture.Command(saved) with { Connections = [saved.Connections[0].Definition with { BaseUrl = "https://other.example.invalid/v1" }] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SaveAsync(fixture.Owner, changed, token));
        Assert.Equal(before, await fixture.SnapshotAsync());
        fixture.Interrupt = () => fixture.Directory.EditAllowed = false; fixture.Gate.Armed = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.ChangeCredentialAsync(fixture.Owner, id, new(2, false, new("SYNTHETIC_REVOKED_KEY", [])), token));
        fixture.Directory.EditAllowed = true; Assert.Equal(before, await fixture.SnapshotAsync()); Assert.Equal(cipher, await fixture.CipherAsync());
        var missingKeys = await new AiProviderRepository(fixture.Db, new AiCredentialProtector(new EphemeralDataProtectionProvider())).ReadAsync(fixture.Owner.Subject, token);
        Assert.Equal("unknown", missingKeys.Connections[0].CredentialState); Assert.Equal(cipher, await fixture.CipherAsync());
        saved = await fixture.Service.ChangeCredentialAsync(fixture.Owner, id, new(2, true, null), token);
        Assert.Equal("not-configured", saved.Connections[0].CredentialState);
        saved = await fixture.Service.SaveAsync(fixture.Owner, changed with { ExpectedVersion = 3 }, token);
        saved = await fixture.Service.ChangeCredentialAsync(fixture.Owner, id, new(4, false, new("SYNTHETIC_NEW_DESTINATION_KEY", [])), token);
        Assert.Equal(5, saved.Version); Assert.Equal("configured", saved.Connections[0].CredentialState);
    }

    [NativeTavernPostgresFact]
    public async Task AiProviderConcurrentEditorsHaveOneAtomicWinnerAndUnchangedEntriesRetainTheirVersions()
    {
        await using var fixture = await AiRegistryFixture.CreateAsync(); var token = CancellationToken.None;
        var saved = await fixture.Service.SaveAsync(fixture.Owner, AiProviderRegistryTests.Graph(), token);
        await using var first = new PlatformDbContext(fixture.Options); await using var second = new PlatformDbContext(fixture.Options);
        var command = AiRegistryFixture.Command(saved); var row = command.Providers[0];
        var results = await Task.WhenAll(Record.ExceptionAsync(() => fixture.MakeService(first).SaveAsync(fixture.Owner, command with { Providers = [row with { Name = "First" }] }, token)),
            Record.ExceptionAsync(() => fixture.MakeService(second).SaveAsync(fixture.Owner, command with { Providers = [row with { Name = "Second" }] }, token)));
        Assert.Single(results, error => error is null);
        Assert.Equal("AI_PROVIDER_CHANGED", Assert.IsType<InvalidOperationException>(Assert.Single(results, error => error is not null)).Message);
        saved = await fixture.Service.ReadAsync(fixture.Owner, token);
        Assert.Equal(2, saved.Version); Assert.Equal(2, saved.Providers[0].Version); Assert.Equal(1, saved.Connections[0].Version); Assert.Equal(1, saved.Models[0].Version);
    }

    private sealed class AiRegistryFixture : IAsyncDisposable
    {
        private static readonly Guid EditGroup = Guid.Parse("7f894491-cafb-48d2-9985-73672a42f585");
        private static readonly Guid LocalGroup = Guid.Parse("54713774-e4cb-449b-906c-39cd3cb05cc8");
        internal DirectoryInfo Keys { get; } = System.IO.Directory.CreateTempSubdirectory("whaledeck-ai-keys-");
        internal AiDirectory Directory { get; } = new();
        internal Sessions Sessions { get; } = new();
        internal TerminalActor Owner { get; } = Actor("ai-provider-" + Guid.NewGuid().ToString("N"));
        internal PlatformDbContext Db { get; }
        internal DbContextOptions<PlatformDbContext> Options { get; }
        internal ConversationCommitGate Gate { get; }
        internal Action Interrupt { get; set; } = () => { };
        internal SwitchingAiProtector Protector { get; }
        internal AiProviderRegistryService Service { get; }
        private AiRegistryFixture()
        {
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(Keys.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Protector = new(new AiCredentialProtector(DataProtectionProvider.Create(Keys)));
            Options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection(), pg => pg.EnableRetryOnFailure(3)).Options;
            Gate = new(() => Interrupt());
            Db = new(new DbContextOptionsBuilder<PlatformDbContext>(Options).AddInterceptors(Gate).Options);
            Service = MakeService(Db);
        }
        internal AiProviderRegistryService MakeService(PlatformDbContext db)
        {
            return new(new(UseGroup.ToString("D")), new(EditGroup.ToString("D"), LocalGroup.ToString("D")), Directory, Sessions, new AiProviderRepository(db, Protector), Protector, TimeProvider.System);
        }
        internal static async Task<AiRegistryFixture> CreateAsync()
        {
            var fixture = new AiRegistryFixture();
            try { await fixture.Db.Database.MigrateAsync(); return fixture; }
            catch { await fixture.DisposeAsync(); throw; }
        }
        internal static SaveAiProviderRegistry Command(AiProviderRegistry value) => new(value.Version,
            value.Providers.Select(item => item.Definition).ToArray(), value.Connections.Select(item => item.Definition).ToArray(),
            value.Models.Select(item => item.Definition).ToArray(), value.Purposes.Select(item => item.Definition).ToArray(), [], []);
        internal async Task<byte[]> CipherAsync() => await Db.Database.SqlQuery<byte[]>($"SELECT protected_value AS \"Value\" FROM ai_provider_credentials WHERE owner_subject={Owner.Subject}").SingleAsync();
        internal async Task<string> SnapshotAsync() => await Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object('registry',(SELECT to_jsonb(r) FROM ai_provider_registries r WHERE owner_subject={Owner.Subject}),
              'providers',(SELECT jsonb_agg(to_jsonb(p) ORDER BY id) FROM ai_providers p WHERE owner_subject={Owner.Subject}),
              'connections',(SELECT jsonb_agg(to_jsonb(c) ORDER BY id) FROM ai_provider_connections c WHERE owner_subject={Owner.Subject}),
              'models',(SELECT jsonb_agg(to_jsonb(m) ORDER BY id) FROM ai_provider_models m WHERE owner_subject={Owner.Subject}),
              'purposes',(SELECT jsonb_agg(to_jsonb(b) ORDER BY purpose) FROM ai_provider_purposes b WHERE owner_subject={Owner.Subject}),
              'credentials',(SELECT jsonb_agg(to_jsonb(s) ORDER BY connection_id) FROM ai_provider_credentials s WHERE owner_subject={Owner.Subject}),
              'audit',(SELECT jsonb_agg(to_jsonb(a) ORDER BY id) FROM audit_events a WHERE actor_subject={Owner.Subject}))::text AS "Value"
            """).SingleAsync();
        public async ValueTask DisposeAsync() { await Db.DisposeAsync(); Keys.Delete(true); }
        internal sealed class AiDirectory : IPrivilegedIdentityDirectory
        {
            internal bool EditAllowed { get; set; } = true;
            internal bool LocalAllowed { get; set; } = true;
            internal bool UseAllowed { get; set; } = true;
            public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
            {
                var groups = new List<string>(); if (UseAllowed) groups.Add(UseGroup.ToString("D"));
                if (EditAllowed) groups.Add(EditGroup.ToString("D")); if (LocalAllowed) groups.Add(LocalGroup.ToString("D"));
                return Task.FromResult(new CurrentUserDto(subject, name, groups, false, DateTimeOffset.UtcNow.AddMinutes(2)));
            }
        }
        internal sealed class SwitchingAiProtector(IAiCredentialProtector inner) : IAiCredentialProtector
        {
            internal bool Fail { get; set; }
            public byte[] Protect(AiCredentialBinding binding, AiCredentialInput input) => Fail ? throw new InvalidOperationException("AI_PROVIDER_CREDENTIAL_UNAVAILABLE") : inner.Protect(binding, input);
            public string State(AiCredentialBinding binding, byte[]? protectedValue) => inner.State(binding, protectedValue);
        }
    }
}
