using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task BuiltinCatalogImportsArePrivateVersionedBoundedAndNeverActivateWithoutUserChoice()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System); var directory = new Directory();
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var repository = new TavernTemplateRepository(db);
        var settings = new TavernTemplateSettingsService(access, repository, new TavernStorySyntaxParser(), TimeProvider.System);
        var catalog = new TavernBuiltinTemplateCatalog(); var service = new TavernTemplateCatalogService(access, catalog, settings);
        var owner = Actor("builtin-template-" + Guid.NewGuid().ToString("N")); var peer = Actor("builtin-peer-" + Guid.NewGuid().ToString("N"));
        var entries = (await service.ReadAsync(owner, token)).Entries;
        var context = entries.Single(item => item.Kind == "context" && item.Name == "ChatML");
        var instruct = entries.Single(item => item.Kind == "instruct" && item.Name == "ChatML");
        var saved = await service.ImportAsync(owner, context.Id, 0, false, token);
        Assert.Equal(TavernTemplateSettingsService.Empty.Draft.Context, saved.Draft.Context); Assert.Null(saved.Draft.ContextPresetId);
        Assert.Equal(context.Id, Assert.Single(saved.Draft.ContextPresets).Id);
        saved = await service.ImportAsync(owner, instruct.Id, 1, false, token);
        Assert.False(saved.Draft.Instruct.Enabled); Assert.Null(saved.Draft.InstructPresetId);
        Assert.Empty((await settings.ReadAsync(peer, token)).Draft.ContextPresets);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(owner, context.Id, 2, false, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(owner, context.Id, 1, true, token));
        saved = await service.ImportAsync(owner, context.Id, 2, true, token);
        Assert.Single(saved.Draft.ContextPresets); Assert.Equal(3, saved.Version);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ImportAsync(owner, Guid.Empty, 3, false, token));
        var filled = saved.Draft with { InstructPresets = [.. Enumerable.Range(0, 63).Select(i =>
            new TavernInstructPreset(Guid.NewGuid(), "private-" + i, new()))] };
        await settings.SaveAsync(owner, new(3, filled), token);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ImportAsync(owner, instruct.Id, 4, false, token));
        await using var reopened = new PlatformDbContext(options);
        var persisted = await new TavernTemplateRepository(reopened).ReadAsync(owner.Subject, token);
        Assert.Equal(4, persisted.Version); Assert.Equal(64, persisted.Draft.ContextPresets.Length + persisted.Draft.InstructPresets.Length);
        directory.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(owner, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ImportAsync(owner, context.Id, 4, true, token));
        directory.RevokedSubject = null;
        Assert.Equal(4, (await settings.ReadAsync(owner, token)).Version);
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject).ToArrayAsync(token);
        Assert.Equal(4, audits.Length); Assert.All(audits, row => Assert.Null(row.DetailJson));
    }
}
