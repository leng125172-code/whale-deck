using System.Net;
using System.Net.Http.Json;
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
    public async Task RegexTransactionsFenceTimedPlansAndRollbackRevocationCancellationAndCompetingConnections()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("regex-transactions-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid(); var chat = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions(); using var previews = new TavernCardImportPreviews(TimeProvider.System);
        TavernCharacters Access(PlatformDbContext context) => new(new(UseGroup.ToString("D")), identities, sessions, new TavernCharacterRepository(context), TimeProvider.System, previews);
        var access = Access(db); await access.SaveAsync(owner, role, new(0, new("Regex role", "", "", "", "seed", [], "")), token);
        var chats = new TavernConversationRepository(db); await chats.CreateAsync(owner, chat, role, "regex transactions", now, static _ => Task.CompletedTask, token);
        var repo = new TavernRegexSettingsRepository(db);
        var rule = new TavernRegexScript("r", "rule", "/seed/g", "out", [], [5], PromptOnly: true);
        async Task Authorize(CancellationToken ct) { await access.GetAsync(owner, role, ct); }
        await repo.SaveAsync(owner, Guid.Empty, new(0, true, [rule]), "save", now, Authorize, token);
        var source = (await chats.ReadContextAsync(owner.Subject, chat, 1, token))!;
        using var keyword = new TavernWorldKeywordRuntimeFactory().Create(token);
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, null, 10000, TavernTokenizer.Cl100kBase, keyword, new TavernTextTokenizer(), token);
        await repo.SaveAsync(owner, Guid.Empty, new(1, true, [rule with { ReplaceString = "changed" }]), "save", now, Authorize, token);
        Assert.Equal("TAVERN_WORLD_TIMED_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => new TavernWorldTimedRepository(db).CommitAsync(owner, chat, 1, prepared, null, now, Authorize, token))).Message);
        var before = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.SaveAsync(owner, Guid.Empty, new(2, false, []), "save", now,
            async ct => { identities.RevokedSubject = owner.Subject; await Authorize(ct); }, token));
        identities.RevokedSubject = null;
        await using var reopened = new PlatformDbContext(options); var reread = new TavernRegexSettingsRepository(reopened);
        Assert.Equal(2, (await reread.ReadAsync(owner.Subject, Guid.Empty, token)).Version);
        Assert.Equal(before, await reopened.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        using (var cancellation = new CancellationTokenSource())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repo.SaveAsync(owner, Guid.Empty, new(2, false, []), "save", now,
                ct => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, cancellation.Token));
        }
        Assert.Equal(2, (await reread.ReadAsync(owner.Subject, Guid.Empty, token)).Version);
        Assert.Equal(before, await reopened.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        async Task<bool> Compete()
        {
            await using var context = new PlatformDbContext(options);
            var current = Access(context);
            try { await new TavernRegexSettingsRepository(context).SaveAsync(owner, Guid.Empty, new(2, true, [rule]), "save", now, ct => current.GetAsync(owner, role, ct), token); return true; }
            catch (InvalidOperationException error) when (error.Message == "TAVERN_REGEX_CHANGED") { return false; }
        }
        var results = await Task.WhenAll(Compete(), Compete()); Assert.Single(results, result => result);
        Assert.Equal(3, (await reread.ReadAsync(owner.Subject, Guid.Empty, token)).Version);
        Assert.Equal(before + 1, await reopened.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        using var gate = new RegexPreviewGate(); var service = new TavernRegexSettingsService(access, repo, chats, gate, TimeProvider.System,
            new(TimeProvider.System, new TavernTimeFormatterFactory()));
        var test = new TestTavernRegex(chat, 1, 3, 0, "seed", new(5, IsPrompt: true));
        var pending = Task.Run(() => service.InspectAsync(owner, test, token), token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal("TAVERN_REGEX_BUSY", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectAsync(owner, test, token))).Message);
        }
        finally { gate.Release.Set(); }
        Assert.Equal("out", (await pending).Result.Text);
        Assert.Equal("out", (await service.InspectAsync(owner, test, token)).Result.Text);
        Assert.Equal("seed", (await chats.ReadContextAsync(owner.Subject, chat, 1, token))!.Messages[0].Text);
    }

    [NativeTavernPostgresFact]
    public async Task RegexStorageBudgetRejectsAtomicallyAndCharacterDeletionReleasesStoredContent()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("regex-budget-" + Guid.NewGuid().ToString("N"));
        var identities = new Directory(); var sessions = new Sessions(); using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), identities, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
        var repo = new TavernRegexSettingsRepository(db); var roles = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray();
        var rule = new TavernRegexScript("large", "large", "/seed/", new string('x', 800000), [], [5]);
        foreach (var role in roles) await access.SaveAsync(owner, role, new(0, new("Budget role", "", "", "", "", [], "")), token);
        for (var index = 0; index < 20; index++)
            await repo.SaveAsync(owner, roles[index], new(0, false, [rule]), "save", now, ct => access.GetAsync(owner, roles[^1], ct), token);
        var auditBefore = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token);
        Assert.Equal("TAVERN_REGEX_BUDGET", (await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(owner, roles[^1], new(0, false, [rule]), "save", now, ct => access.GetAsync(owner, roles[^1], ct), token))).Message);
        Assert.Equal(0, (await repo.ReadAsync(owner.Subject, roles[^1], token)).Version);
        Assert.Equal(auditBefore, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        Assert.Equal("TAVERN_CHARACTER_VERSION_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => access.DeleteAsync(owner, roles[0], 1, token))).Message);
        await access.DeleteAsync(owner, roles[0], (await access.GetAsync(owner, roles[0], token)).Version, token);
        await repo.SaveAsync(owner, roles[^1], new(0, false, [rule]), "save", now, ct => access.GetAsync(owner, roles[^1], ct), token);
        Assert.Equal(1, (await repo.ReadAsync(owner.Subject, roles[^1], token)).Version);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => repo.ReadAsync(owner.Subject, roles[0], token));
        var importedOwner = Actor("regex-original-" + Guid.NewGuid().ToString("N")); var importedRole = Guid.NewGuid();
        await access.SaveAsync(importedOwner, importedRole, new(0, new("Imported role", "", "", "", "", [], "")), token);
        var portable = JsonSerializer.SerializeToUtf8Bytes(new { id = "large", scriptName = "large", findRegex = "/seed/", replaceString = new string('x', 800000), placement = (int[])[5] });
        var imported = TavernRegexJson.Read(portable); TavernRegexSettingsService.Validate(new(0, true, imported));
        await repo.SaveAsync(importedOwner, Guid.Empty, new(0, true, imported), "import", now, ct => access.GetAsync(importedOwner, importedRole, ct), token);
        var stored = await repo.ReadAsync(importedOwner.Subject, Guid.Empty, token);
        Assert.Equal(800000, Assert.Single(stored.Scripts).Source!.Value.GetProperty("replaceString").GetString()!.Length);
        Assert.Equal(800000, Assert.Single(TavernRegexJson.Read(TavernRegexJson.Write(stored.Scripts))).ReplaceString.Length);
    }

    private sealed class RegexPreviewGate : ITavernRegexRuntimeFactory, IDisposable
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEventSlim Release { get; } = new();
        public void Dispose() => Release.Dispose();
        public ITavernRegexRuntime Create(CancellationToken token) => new GatedRegex(this, token);
        private sealed class GatedRegex(RegexPreviewGate gate, CancellationToken token) : ITavernRegexRuntime
        {
            private readonly ITavernRegexRuntime inner = new TavernRegexRuntimeFactory().Create(token);
            public TavernRegexMatch[]? Matches(string expression, string text)
            { gate.Entered.TrySetResult(); if (!gate.Release.Wait(TimeSpan.FromSeconds(10), token)) throw new TimeoutException(); return inner.Matches(expression, text); }
            public void Dispose() => inner.Dispose();
        }
    }

    private static async Task VerifyRegexSettings(HttpClient owner, HttpClient peer, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        var token = CancellationToken.None; const string root = "/api/v1/tavern/regex";
        var globalPath = root + "/" + Guid.Empty.ToString("D"); var role = Guid.NewGuid(); var chat = Guid.NewGuid();
        var path = root + "/" + role.ToString("D");
        var global = new TavernRegexScript("global-rule", "global", "/seed/g", "one", [], [5], PromptOnly: true);
        var scoped = Assert.Single(TavernRegexJson.Read("""{"id":"role-rule","scriptName":"role","findRegex":"/one/g","replaceString":"{{char}}-$0","placement":[5],"promptOnly":true,"characterAllowed":true,"vendor":{"value":"<img src=x onerror=alert(1)>"}}"""u8.ToArray()));
        using (var response = await anonymous.GetAsync(globalPath)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(globalPath)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}", new SaveTavernCharacter(0, new("a+b", "", "", "", "seed {{char}}", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(role, "regex preview")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await peer.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await peer.PutAsJsonAsync(path, new SaveTavernRegexSettings(0, true, [scoped]))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False((await owner.GetFromJsonAsync<TavernRegexSettings>(path))!.Enabled);
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).ToArray(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(0, true, [global])); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        var origin = owner.DefaultRequestHeaders.GetValues("Origin").ToArray(); owner.DefaultRequestHeaders.Remove("Origin"); owner.DefaultRequestHeaders.Add("Origin", "https://invalid.example");
        try { using var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(0, true, [global])); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Remove("Origin"); owner.DefaultRequestHeaders.Add("Origin", origin); }
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(0, true, [global]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernRegexSettings(0, false, [scoped]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernRegexSettings(0, true, []))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var source = (await new TavernConversationRepository(db).ReadContextAsync("tavern-http-source-order", chat, 1, token))!;
        var raw = source.Messages[0].Text; var auditBefore = await db.AuditEvents.CountAsync(token);
        var command = new TestTavernRegex(chat, 1, 1, 1, "seed", new(5, IsPrompt: true));
        async Task<TavernRegexInspection> Inspect(TestTavernRegex request)
        {
            using var response = await owner.PostAsJsonAsync(root + "/test", request); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernRegexInspection>())!;
        }
        var disabled = await Inspect(command); Assert.Equal("one", disabled.Result.Text); Assert.False(disabled.Persisted);
        Assert.Contains(disabled.Result.Decisions, decision => decision.Scope == "character" && decision.Status == "scope-not-allowed");
        Assert.Equal(auditBefore, await db.AuditEvents.CountAsync(token));
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernRegexSettings(1, true, [scoped]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(root + "/test", command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var enabled = await Inspect(command with { CharacterVersion = 2 }); Assert.Equal("a+b-one", enabled.Result.Text);
        using (var response = await peer.PostAsJsonAsync(root + "/test", command with { CharacterVersion = 2 })) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.GetAsync(path + "/export?expectedVersion=1")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        byte[] exported;
        using (var response = await owner.GetAsync(path + "/export?expectedVersion=2"))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType); exported = await response.Content.ReadAsByteArrayAsync(); }
        Assert.Contains("<img src=x onerror=alert(1)>", Assert.Single(TavernRegexJson.Read(exported)).Source!.Value.GetProperty("vendor").GetProperty("value").GetString());
        using (var response = await owner.PutAsync(path + "/import?expectedVersion=2", new StringContent("{\"scripts\":[],\"scripts\":[]}", Encoding.UTF8, "application/json"))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2, (await owner.GetFromJsonAsync<TavernRegexSettings>(path))!.Version);
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernRegexSettings(2, false, [scoped]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsync(path + "/import?expectedVersion=3", new ByteArrayContent(exported) { Headers = { ContentType = new("application/json") } }))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.False((await response.Content.ReadFromJsonAsync<TavernRegexSettings>())!.Enabled); }
        using (var response = await owner.PostAsJsonAsync(globalPath + "/move", new MoveTavernRegexScript(role, 1, 4, global.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); var moved = (await response.Content.ReadFromJsonAsync<TavernRegexMoveResult>())!;
            Assert.Empty(moved.Source.Scripts); Assert.Equal(2, moved.Source.Version); Assert.Equal(5, moved.Target.Version); Assert.False(moved.Target.Enabled);
            Assert.Equal([scoped.Id, global.Id], moved.Target.Scripts.Select(rule => rule.Id));
        }
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(2, true, [scoped]))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(globalPath + "/move", new MoveTavernRegexScript(role, 3, 5, scoped.Id))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(3, (await owner.GetFromJsonAsync<TavernRegexSettings>(globalPath))!.Version); Assert.Equal(5, (await owner.GetFromJsonAsync<TavernRegexSettings>(path))!.Version);
        using (var response = await owner.PostAsJsonAsync(path + "/move", new MoveTavernRegexScript(Guid.Empty, 5, 3, global.Id))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reopened = (await new TavernConversationRepository(db).ReadContextAsync("tavern-http-source-order", chat, 1, token))!;
        Assert.Equal(raw, reopened.Messages[0].Text); Assert.Equal(4, reopened.Regex!.Global.Version); Assert.Equal(6, reopened.Regex.Character.Version);
        Assert.Null(reopened.TimedWorld?.State.Sticky.FirstOrDefault());
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(4, true, []))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{role:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var latestRole = (await owner.GetFromJsonAsync<TavernCharacter>($"/api/v1/tavern/characters/{role:D}"))!;
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{role:D}?expectedVersion={latestRole.Version}")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var cleared = await db.Database.SqlQuery<bool>($"""SELECT (NOT enabled AND scripts_json = '[]'::jsonb AND version = 7) AS "Value" FROM tavern_regex_settings WHERE owner_subject = {"tavern-http-source-order"} AND target_id = {role}""").SingleAsync(token);
        Assert.True(cleared);
        Assert.All(await db.AuditEvents.AsNoTracking().Where(row => row.Action.StartsWith("tavern.regex.")).ToArrayAsync(token), audit => Assert.Null(audit.DetailJson));
    }
}
