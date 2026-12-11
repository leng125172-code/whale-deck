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
    public async Task SystemPromptsPersistPrivatelyFreezeInContextAndRenderTextWithoutChangingChatPromptSettingsOrHistory()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System); var directory = new Directory();
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var repository = new TavernTemplateRepository(db);
        var settings = new TavernTemplateSettingsService(access, repository, new TavernStorySyntaxParser(), TimeProvider.System);
        var owner = Actor("system-template-" + Guid.NewGuid().ToString("N")); var peer = Actor("system-peer-" + Guid.NewGuid().ToString("N"));
        var role = Guid.NewGuid(); await access.SaveAsync(owner, role, new(0, new("System role", "DESC", "", "", "hello", [], "",
            new(SystemPrompt: "ROLE {{original}}", PostHistoryInstructions: "ROLEPOST {{original}}"))), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "system templates"), token);
        var archive = await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token);
        await new TavernPrompts(access, new TavernPromptRepository(db), TimeProvider.System).SaveAsync(owner,
            new(0, new("CHAT MAIN", "CHAT AUX", "CHAT POST", [], true, true)), token);
        var id = Guid.NewGuid();
        await using var input = new MemoryStream(Encoding.UTF8.GetBytes("""{"name":"Private system","content":"TEXT {{char}}","post_history":"END","vendor":{"n":900719925474099312345}}"""));
        var saved = await settings.ImportAsync(owner, "sysprompt", id, 0, false, input, token);
        Assert.False(saved.Draft.SystemPromptEnabled); Assert.Null(saved.Draft.SystemPromptPresetId);
        Assert.Empty((await settings.ReadAsync(peer, token)).Draft.SystemPromptPresets);
        var selected = Assert.Single(saved.Draft.SystemPromptPresets);
        saved = await settings.SaveAsync(owner, new(1, saved.Draft with { SystemPromptEnabled = true, SystemPrompt = selected.Definition,
            SystemPromptPresetId = id, Context = new() { StoryString = "{{system}}/{{description}}" } }), token);
        var source = (await new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token))!;
        Assert.Equal(2, source.Templates!.Version); Assert.True(source.Templates.Draft.SystemPromptEnabled);
        var macros = new TavernIdentityMacros(source, null, token);
        var rendered = new TavernStoryTemplate(new TavernStorySyntaxParser()).RenderText(source.Templates.Draft, source.Prompts!.Draft,
            source.Character, new(Description: source.Character.Description), text => macros.Expand(text),
            (text, original) => macros.Expand(TavernPromptOverride.Resolve(true, text, original, TavernContext.MaximumBytes, token)), text => macros.Expand(text), token);
        Assert.Equal("ROLE TEXT System role/DESC\n", rendered.Content); Assert.Equal("ROLEPOST END", rendered.PostHistory);
        Assert.Equal("CHAT MAIN", source.Prompts.Draft.Main); Assert.Equal("CHAT POST", source.Prompts.Draft.PostHistory);
        using var exported = JsonDocument.Parse(await settings.ExportAsync(owner, "sysprompt", id, 2, token));
        Assert.Equal("900719925474099312345", exported.RootElement.GetProperty("vendor").GetProperty("n").GetRawText());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => settings.ExportAsync(peer, "sysprompt", id, 0, token));
        var inspection = new TavernContext(access, new TavernConversationRepository(db), new TavernTextTokenizer(), new(TimeProvider.System, new TavernTimeFormatterFactory()));
        var first = await inspection.InspectAsync(owner, chat.Id, chat.Version, null, 8192, "normal", token);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, null, 8192, TavernTokenizer.Cl100kBase,
            runtime, new TavernTextTokenizer(), token);
        await settings.SaveAsync(owner, new(2, saved.Draft with { SystemPrompt = new() { Content = "NEW", PostHistory = "NEW END" } }), token);
        Assert.Equal("TEXT {{char}}", source.Templates.Draft.SystemPrompt.Content);
        var second = await inspection.InspectAsync(owner, chat.Id, chat.Version, null, 8192, "normal", token);
        Assert.Equal(first.Items, second.Items); Assert.NotEqual(first.SnapshotHash, second.SnapshotHash);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new TavernWorldTimedRepository(db).CommitAsync(owner,
            chat.Id, chat.Version, prepared, null, DateTimeOffset.UtcNow, _ => Task.CompletedTask, token));
        directory.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.SaveAsync(owner, new(3, saved.Draft), token));
        directory.RevokedSubject = null;
        Assert.Equal(3, (await settings.ReadAsync(owner, token)).Version);
        Assert.Equal(archive, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
        // Existing JSON rows without the new fields retain an empty, disabled system template.
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_template_settings SET settings_json=settings_json-'SystemPrompt'-'SystemPromptEnabled'-'SystemPromptPresets'-'SystemPromptPresetId' WHERE owner_subject={owner.Subject}", token));
        var legacy = await settings.ReadAsync(owner, token);
        Assert.False(legacy.Draft.SystemPromptEnabled); Assert.Empty(legacy.Draft.SystemPromptPresets);
        Assert.Equal(3, legacy.Version);
        Assert.Equal(new TavernSystemPromptTemplate(), legacy.Draft.SystemPrompt);
    }
}
