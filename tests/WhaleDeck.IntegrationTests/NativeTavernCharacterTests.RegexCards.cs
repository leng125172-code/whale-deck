using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task CardRulesImportDisabledAndSurviveCopyAllFormatsAndBidirectionalMoves()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("regex-cards-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions(); using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D"), UseGroup.ToString("D")), identities, sessions,
            new TavernCharacterRepository(db), TimeProvider.System, previews);
        using (var card = JsonDocument.Parse(RegexCardBytes("IMPORTED:$0")))
            await access.ImportAsync(owner, role, 0, card.RootElement, false, token);
        var repo = new TavernRegexSettingsRepository(db);
        var imported = await repo.ReadAsync(owner.Subject, role, token);
        Assert.Equal(1, imported.Version); Assert.False(imported.Enabled);
        var script = Assert.Single(imported.Scripts); Assert.StartsWith("embedded-", script.Id, StringComparison.Ordinal);
        var enabled = await repo.SaveAsync(owner, role, new(imported.Version, true, [script with { ReplaceString = "CURRENT:$0" }]),
            "save", now, ct => access.GetAsync(owner, role, ct), token);
        var current = await access.GetAsync(owner, role, token); Assert.Equal(2, current.Version);
        var json = await access.ExportAsync(owner, role, token, current.Version);
        Assert.Equal("CURRENT:$0", Assert.Single(TavernCharacterCard.ReadRegex(Encoding.UTF8.GetString(json))!).ReplaceString);
        Assert.Equal("TAVERN_CHARACTER_VERSION_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() => access.ExportAsync(owner, role, token, 1))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => access.CopyAsync(owner, role, new(Guid.NewGuid(), 1, "stale"), token));
        var copyId = Guid.NewGuid(); await access.CopyAsync(owner, role, new(copyId, current.Version, "copied"), token);
        var copied = await repo.ReadAsync(owner.Subject, copyId, token);
        Assert.False(copied.Enabled); Assert.Equal(script.Id, Assert.Single(copied.Scripts).Id);
        var png = await access.ExportPngAsync(owner, role, token, current.Version);
        var charx = await access.ExportCharxAsync(owner, role, token, current.Version);
        foreach (var format in new[] { "json", "png", "charx" })
        {
            var id = Guid.NewGuid();
            if (format == "json")
            {
                using var card = JsonDocument.Parse(json); await access.ImportAsync(owner, id, 0, card.RootElement, false, token);
            }
            else
            {
                using var stream = new MemoryStream(format == "png" ? png : charx);
                if (format == "png") await access.ImportPngAsync(owner, id, 0, stream, false, token);
                else await access.ImportCharxAsync(owner, id, 0, stream, false, token);
            }
            var state = await repo.ReadAsync(owner.Subject, id, token);
            Assert.False(state.Enabled); var actual = Assert.Single(state.Scripts);
            Assert.Equal("CURRENT:$0", actual.ReplaceString); Assert.Equal(script.Id, actual.Id);
            Assert.Equal("<img src=x onerror=alert(1)>", actual.Source!.Value.GetProperty("vendor").GetProperty("text").GetString());
        }
        var moved = await repo.MoveAsync(owner, role, new(Guid.Empty, enabled.Version, 0, script.Id), now, ct => access.GetAsync(owner, role, ct), token);
        Assert.Empty(moved.Source.Scripts); Assert.Single(moved.Target.Scripts);
        Assert.Empty(TavernCharacterCard.ReadRegex(Encoding.UTF8.GetString(await access.ExportAsync(owner, role, token)))!);
        Assert.Equal(3, (await access.GetAsync(owner, role, token)).Version);
        copied = await repo.SaveAsync(owner, copyId, new(copied.Version, false, []), "save", now, ct => access.GetAsync(owner, copyId, ct), token);
        moved = await repo.MoveAsync(owner, Guid.Empty, new(copyId, moved.Target.Version, copied.Version, script.Id), now, ct => access.GetAsync(owner, copyId, ct), token);
        Assert.False(moved.Target.Enabled); Assert.Equal("CURRENT:$0", Assert.Single(moved.Target.Scripts).ReplaceString);
        var replacementVersion = (await access.GetAsync(owner, copyId, token)).Version;
        using (var card = JsonDocument.Parse(RegexCardBytes("REPLACED:$0")))
            await access.ImportAsync(owner, copyId, replacementVersion, card.RootElement, false, token);
        var replaced = await repo.ReadAsync(owner.Subject, copyId, token);
        Assert.False(replaced.Enabled); Assert.Equal("REPLACED:$0", Assert.Single(replaced.Scripts).ReplaceString);
        await repo.SaveAsync(owner, copyId, new(replaced.Version, true, replaced.Scripts), "save", now, ct => access.GetAsync(owner, copyId, ct), token);
        using (var card = JsonDocument.Parse(RegexCardBytes("unused", false)))
            await access.ImportAsync(owner, copyId, (await access.GetAsync(owner, copyId, token)).Version, card.RootElement, false, token);
        var cleared = await repo.ReadAsync(owner.Subject, copyId, token); Assert.False(cleared.Enabled); Assert.Empty(cleared.Scripts);

        // Reproduce a pre-settings-table card: source exists, no materialized rule row.
        var legacyId = Guid.NewGuid();
        using (var card = JsonDocument.Parse(RegexCardBytes("legacy")))
            await access.ImportAsync(owner, legacyId, 0, card.RootElement, false, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tavern_regex_settings WHERE owner_subject = {owner.Subject} AND target_id = {legacyId}", token);
        var beforeReads = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token);
        var legacy = await repo.ReadAsync(owner.Subject, legacyId, token);
        Assert.Equal(0, legacy.Version); Assert.False(legacy.Enabled);
        var legacyScript = Assert.Single(legacy.Scripts);
        await using (var reopened = new PlatformDbContext(options))
            Assert.Equal(legacyScript.Id, Assert.Single((await new TavernRegexSettingsRepository(reopened).ReadAsync(owner.Subject, legacyId, token)).Scripts).Id);
        Assert.Equal(beforeReads, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        var chatId = Guid.NewGuid(); var chats = new TavernConversationRepository(db);
        await chats.CreateAsync(owner, chatId, legacyId, "legacy card", now, static _ => Task.CompletedTask, token);
        var beforeContext = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token);
        var snapshot = (await chats.ReadContextAsync(owner.Subject, chatId, 1, token))!;
        Assert.False(snapshot.Regex!.Character.Enabled);
        Assert.Equal(legacyScript.Id, Assert.Single(snapshot.Regex.Character.Scripts).Id);
        Assert.Equal(beforeContext, await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM tavern_regex_settings WHERE owner_subject = {owner.Subject} AND target_id = {legacyId}""").SingleAsync(token));
        var global = await repo.ReadAsync(owner.Subject, Guid.Empty, token);
        var legacyMove = await repo.MoveAsync(owner, legacyId, new(Guid.Empty, 0, global.Version, legacyScript.Id), now,
            ct => access.GetAsync(owner, legacyId, ct), token);
        Assert.Empty(legacyMove.Source.Scripts); Assert.Equal(legacyScript.Id, Assert.Single(legacyMove.Target.Scripts).Id);
        Assert.Empty(TavernCharacterCard.ReadRegex(Encoding.UTF8.GetString(await access.ExportAsync(owner, legacyId, token)))!);
    }

    [NativeTavernPostgresFact]
    public async Task CardAndRuleWritesRollbackTogetherAndCompeteAcrossSeparateConnections()
    {
        var token = CancellationToken.None; var now = DateTimeOffset.UtcNow;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("regex-card-atomic-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        var identities = new Directory(); var sessions = new Sessions(); using var previews = new TavernCardImportPreviews(TimeProvider.System);
        TavernCharacters Access(PlatformDbContext context) => new(new(UseGroup.ToString("D"), UseGroup.ToString("D")), identities, sessions,
            new TavernCharacterRepository(context), TimeProvider.System, previews);
        var access = Access(db);
        using (var card = JsonDocument.Parse(RegexCardBytes("original"))) await access.ImportAsync(owner, role, 0, card.RootElement, false, token);
        var original = await access.GetAsync(owner, role, token); var regex = await new TavernRegexSettingsRepository(db).ReadAsync(owner.Subject, role, token);
        var beforeAudit = await db.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token);
        using var replacement = JsonDocument.Parse(RegexCardBytes("card")); var parsed = TavernCharacterCard.Read(replacement.RootElement);
        var content = new TavernCardContent(parsed.SourceJson, null, null, false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernCharacterRepository(db).UpdateAsync(owner, role, original.Version,
            parsed.Draft, now, token, content, authorize: async ct => { identities.RevokedSubject = owner.Subject; await access.GetAsync(owner, role, ct); }));
        identities.RevokedSubject = null;
        using (var cancellation = new CancellationTokenSource())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TavernCharacterRepository(db).UpdateAsync(owner, role, original.Version,
                parsed.Draft, now, cancellation.Token, content, authorize: ct => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }));
        await using (var reopened = new PlatformDbContext(options))
        {
            Assert.Equal(original.Version, (await Access(reopened).GetAsync(owner, role, token)).Version);
            Assert.Equal(regex.Version, (await new TavernRegexSettingsRepository(reopened).ReadAsync(owner.Subject, role, token)).Version);
            Assert.Equal(beforeAudit, await reopened.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
        }
        async Task<string?> Compete(bool card)
        {
            await using var context = new PlatformDbContext(options); var current = Access(context);
            try
            {
                if (card) await new TavernCharacterRepository(context).UpdateAsync(owner, role, original.Version, parsed.Draft, now, token, content,
                    authorize: ct => current.GetAsync(owner, role, ct));
                else await new TavernRegexSettingsRepository(context).SaveAsync(owner, role, new(regex.Version, true, [regex.Scripts[0] with { ReplaceString = "rule" }]),
                    "save", now, ct => current.GetAsync(owner, role, ct), token);
                return card ? "card" : "rule";
            }
            catch (InvalidOperationException error) when (error.Message is "TAVERN_CHARACTER_VERSION_CHANGED" or "TAVERN_REGEX_CHANGED") { return null; }
        }
        var winners = await Task.WhenAll(Compete(true), Compete(false)); var winner = Assert.Single(winners, value => value is not null);
        await using var final = new PlatformDbContext(options); var finalAccess = Access(final);
        var saved = await new TavernRegexSettingsRepository(final).ReadAsync(owner.Subject, role, token);
        var exported = await finalAccess.ExportAsync(owner, role, token);
        Assert.Equal(winner, Assert.Single(saved.Scripts).ReplaceString);
        Assert.Equal(winner, Assert.Single(TavernCharacterCard.ReadRegex(Encoding.UTF8.GetString(exported))!).ReplaceString);
        Assert.Equal(original.Version + 1, (await finalAccess.GetAsync(owner, role, token)).Version);
        Assert.Equal(regex.Version + 1, saved.Version);
        Assert.Equal(winner == "rule", saved.Enabled);
        Assert.Equal(beforeAudit + (winner == "card" ? 2 : 1), await final.AuditEvents.CountAsync(row => row.ActorSubject == owner.Subject, token));
    }

    private static async Task VerifyCardRegexHttp(HttpClient owner, HttpClient peer, HttpClient anonymous)
    {
        var role = Guid.NewGuid(); var path = $"/api/v1/tavern/characters/{role:D}";
        using (var body = new ByteArrayContent(RegexCardBytes("HTTP-imported")))
        {
            body.Headers.ContentType = new("application/json");
            using var response = await owner.PutAsync(path + "/card?expectedVersion=0", body);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var scopePath = $"/api/v1/tavern/regex/{role:D}";
        var scope = (await owner.GetFromJsonAsync<TavernRegexSettings>(scopePath))!;
        Assert.False(scope.Enabled); Assert.Single(scope.Scripts);
        using (var response = await anonymous.GetAsync(scopePath)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await peer.GetAsync(scopePath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(scopePath,
            new SaveTavernRegexSettings(scope.Version, true, [scope.Scripts[0] with { ReplaceString = "HTTP-current" }])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var current = (await owner.GetFromJsonAsync<TavernCharacter>(path))!; Assert.Equal(2, current.Version);
        foreach (var suffix in new[] { "", ".png", ".charx" })
        {
            using (var stale = await owner.GetAsync(path + "/card" + suffix + "?expectedVersion=1"))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var response = await owner.GetAsync(path + "/card" + suffix + "?expectedVersion=" + current.Version);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var roundTrip = Guid.NewGuid(); var roundTripPath = $"/api/v1/tavern/characters/{roundTrip:D}";
            using (var body = new ByteArrayContent(bytes))
            {
                body.Headers.ContentType = new(suffix == ".png" ? "image/png" : suffix == ".charx" ? "application/zip" : "application/json");
                using var imported = await owner.PutAsync(roundTripPath + "/card" + suffix + "?expectedVersion=0", body);
                Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
            }
            var importedScope = (await owner.GetFromJsonAsync<TavernRegexSettings>($"/api/v1/tavern/regex/{roundTrip:D}"))!;
            Assert.False(importedScope.Enabled);
            var script = Assert.Single(importedScope.Scripts);
            Assert.Equal("HTTP-current", script.ReplaceString);
            Assert.Equal(scope.Scripts[0].Id, script.Id);
            Assert.Equal("<img src=x onerror=alert(1)>", script.Source!.Value.GetProperty("vendor").GetProperty("text").GetString());
            using var deleted = await owner.DeleteAsync(roundTripPath + "?expectedVersion=1"); Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=" + current.Version)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(scopePath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static byte[] RegexCardBytes(string replacement, bool include = true)
    {
        var extensions = new Dictionary<string, object?> { ["unrelated"] = new { keep = true } };
        if (include) extensions["regex_scripts"] = new[] { new { scriptName = "embedded", findRegex = "/seed/g", replaceString = replacement,
            placement = (int[])[5], promptOnly = true, vendor = new { text = "<img src=x onerror=alert(1)>" } } };
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            spec = "chara_card_v3",
            spec_version = "3.0",
            data = new
            {
                name = "Embedded role",
                description = "",
                personality = "",
                scenario = "",
                first_mes = "seed",
                mes_example = "",
                extensions
            }
        });
    }
}
