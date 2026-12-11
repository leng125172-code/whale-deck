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
    public async Task TemplatePresetImportPersistsMetadataKeepsReplacementOrderAndNeverActivatesOrLeaksAcrossOwners()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var directory = new Directory(); var sessions = new Sessions();
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
        var service = new TavernTemplateSettingsService(access, new TavernTemplateRepository(db), new TavernStorySyntaxParser(), TimeProvider.System);
        var owner = Actor("transfer-template-" + Guid.NewGuid().ToString("N")); var peer = Actor("transfer-peer-" + Guid.NewGuid().ToString("N"));
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        async Task<TavernTemplateSettings> Import(Guid id, long version, string name, bool replace = false)
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"name\":\"" + name + "\",\"input_sequence\":\"I\",\"activation_regex\":\"/model/i\",\"vendor\":{\"preserved\":true}}"));
            return await service.ImportAsync(owner, "instruct", id, version, replace, stream, token);
        }
        await Import(first, 0, "first"); var saved = await Import(second, 1, "second");
        Assert.Null(saved.Draft.InstructPresetId); Assert.False(saved.Draft.Instruct.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Import(first, 2, "overwrite"));
        saved = await Import(first, 2, "renamed", true); Assert.Equal(new[] { first, second }, saved.Draft.InstructPresets.Select(item => item.Id));
        await using var reopened = new PlatformDbContext(options);
        var persisted = await new TavernTemplateRepository(reopened).ReadAsync(owner.Subject, token);
        using var original = JsonDocument.Parse(persisted.Draft.InstructPresets[0].Source!);
        Assert.True(original.RootElement.GetProperty("vendor").GetProperty("preserved").GetBoolean());
        using var export = JsonDocument.Parse(await service.ExportAsync(owner, "instruct", first, 3, token));
        Assert.Equal("renamed", export.RootElement.GetProperty("name").GetString());
        Assert.True(export.RootElement.GetProperty("vendor").GetProperty("preserved").GetBoolean());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ExportAsync(peer, "instruct", first, 0, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync(owner, "instruct", first, 2, token));
        directory.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExportAsync(owner, "instruct", first, 3, token));
        directory.RevokedSubject = null;
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject).ToArrayAsync(token);
        Assert.Equal(3, audits.Length); Assert.All(audits, row => Assert.Null(row.DetailJson));
    }
}
