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
    // Exercise the real HTTP/BFF/CSRF boundary with valid, otherwise writable
    // commands. A rejected move must preserve both scopes and the embedded card.
    private static async Task VerifyRegexPermissionMatrix(HttpClient owner, HttpClient peer, HttpClient anonymous,
        HttpClient denied, Directory directory, PlatformDbContext db)
    {
        const string subject = "tavern-http-regex-permissions";
        const string peerSubject = "tavern-http-regex-permissions-peer";
        const string root = "/api/v1/tavern/regex/";
        var role = Guid.NewGuid(); var destination = Guid.NewGuid(); var foreignRole = Guid.NewGuid(); var chat = Guid.NewGuid();
        var globalPath = root + Guid.Empty.ToString("D"); var rolePath = root + role.ToString("D");
        var rule = new TavernRegexScript("private-owner-rule", "owner", "/seed/g", "private replacement", [], [5], PromptOnly: true);
        var scoped = rule with { Id = "private-character-rule" };
        var peerRule = rule with { Id = "private-peer-rule", ReplaceString = "peer private replacement" };
        var csrf = new Dictionary<HttpClient, string>();
        foreach (var client in new[] { owner, peer, denied })
            csrf[client] = (await client.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Token;
        foreach (var (client, id) in new[] { (owner, role), (owner, destination), (peer, foreignRole) })
            await Expect(client, HttpMethod.Put, $"/api/v1/tavern/characters/{id:D}",
                new SaveTavernCharacter(0, new("permission role", "private card", "", "", "seed", [], "")), HttpStatusCode.Created);
        await Expect(owner, HttpMethod.Put, $"/api/v1/ai/conversations/{chat:D}",
            new CreateTavernConversation(role, "permission history"), HttpStatusCode.OK);
        await Expect(owner, HttpMethod.Put, globalPath, new SaveTavernRegexSettings(0, true, [rule]), HttpStatusCode.OK);
        await Expect(owner, HttpMethod.Put, rolePath, new SaveTavernRegexSettings(0, true, [scoped]), HttpStatusCode.OK);
        await Expect(peer, HttpMethod.Put, globalPath, new SaveTavernRegexSettings(0, true, [peerRule]), HttpStatusCode.OK);
        await Expect(peer, HttpMethod.Put, root + foreignRole.ToString("D"), new SaveTavernRegexSettings(0, true, [peerRule]), HttpStatusCode.OK);
        var inspect = new TestTavernRegex(chat, 1, 1, 1, "seed", new(5, IsPrompt: true));
        var portable = Encoding.UTF8.GetString(TavernRegexJson.Write([scoped]));
        var writes = new (HttpMethod Method, string Path, object Body)[]
        {
            (HttpMethod.Put, rolePath, new SaveTavernRegexSettings(1, false, [])),
            (HttpMethod.Put, rolePath + "/import?expectedVersion=1", portable),
            (HttpMethod.Post, rolePath + "/move", new MoveTavernRegexScript(destination, 1, 0, scoped.Id)),
            (HttpMethod.Post, globalPath + "/move", new MoveTavernRegexScript(role, 1, 1, rule.Id)),
            (HttpMethod.Post, root + "test", inspect)
        };
        // Positive controls establish that the sessions, versions and test body
        // work before the same commands are rejected at the access boundary.
        await Expect(owner, HttpMethod.Post, root + "test", inspect, HttpStatusCode.OK);
        Assert.Equal("peer private replacement", (await peer.GetFromJsonAsync<TavernRegexSettings>(globalPath))!.Scripts[0].ReplaceString);
        var before = await Snapshot();
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            foreach (var path in new[] { globalPath, rolePath, globalPath + "/export?expectedVersion=1", rolePath + "/export?expectedVersion=1" })
                await Expect(client, HttpMethod.Get, path, null, status);
            foreach (var request in writes) await Expect(client, request.Method, request.Path, request.Body, status);
            Assert.Equal(before, await Snapshot());
        }
        foreach (var path in new[] { rolePath, rolePath + "/export?expectedVersion=1" })
            await Expect(peer, HttpMethod.Get, path, null, HttpStatusCode.NotFound);
        foreach (var request in writes) await Expect(peer, request.Method, request.Path, request.Body, HttpStatusCode.NotFound);
        // Check foreign ownership in either side of a move, including an owned
        // source containing the requested script; no partial removal is allowed.
        await Expect(owner, HttpMethod.Post, globalPath + "/move",
            new MoveTavernRegexScript(foreignRole, 1, 1, rule.Id), HttpStatusCode.NotFound);
        await Expect(owner, HttpMethod.Post, root + foreignRole.ToString("D") + "/move",
            new MoveTavernRegexScript(Guid.Empty, 1, 1, peerRule.Id), HttpStatusCode.NotFound);
        Assert.Equal(before, await Snapshot());
        foreach (var request in writes)
        {
            await Expect(owner, request.Method, request.Path, request.Body, HttpStatusCode.BadRequest, sendCsrf: false);
            await Expect(owner, request.Method, request.Path, request.Body, HttpStatusCode.Forbidden, crossOrigin: true);
            Assert.Equal(before, await Snapshot());
        }
        var previousRevocation = directory.RevokedSubject;
        try
        {
            directory.RevokedSubject = subject;
            foreach (var path in new[] { globalPath, rolePath, globalPath + "/export?expectedVersion=1", rolePath + "/export?expectedVersion=1" })
                await Expect(owner, HttpMethod.Get, path, null, HttpStatusCode.Forbidden);
            foreach (var request in writes) await Expect(owner, request.Method, request.Path, request.Body, HttpStatusCode.Forbidden);
        }
        finally { directory.RevokedSubject = previousRevocation; }
        Assert.Equal(before, await Snapshot());

        async Task Expect(HttpClient client, HttpMethod method, string path, object? body, HttpStatusCode status,
            bool sendCsrf = true, bool crossOrigin = false)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = body is string raw ? new StringContent(raw, Encoding.UTF8, "application/json") : JsonContent.Create(body, body.GetType());
            request.Headers.Add("Origin", crossOrigin ? "https://invalid.example" : client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            if (sendCsrf && csrf.TryGetValue(client, out var value)) request.Headers.Add(CsrfHeader, value);
            using var response = await client.SendAsync(request);
            Assert.True(response.StatusCode == status, $"{method} {path}: expected {(int)status}, got {(int)response.StatusCode}");
        }

        async Task<string> Snapshot()
        {
            var values = new List<JsonElement>();
            foreach (var (client, paths) in new[]
            {
                (owner, new[] { globalPath, rolePath, root + destination.ToString("D"), $"/api/v1/tavern/characters/{role:D}",
                    $"/api/v1/tavern/characters/{destination:D}", $"/api/v1/ai/conversations/{chat:D}" }),
                (peer, new[] { globalPath, root + foreignRole.ToString("D"), $"/api/v1/tavern/characters/{foreignRole:D}" })
            })
                foreach (var path in paths)
                {
                    using var response = await client.GetAsync(path); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    values.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).Clone());
                }
            var auditIds = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == subject || row.ActorSubject == peerSubject)
                .OrderBy(row => row.Id).Select(row => row.Id).ToArrayAsync();
            var storedCards = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == subject || row.OwnerSubject == peerSubject)
                .OrderBy(row => row.OwnerSubject).ThenBy(row => row.Id)
                .Select(row => new { row.OwnerSubject, row.Id, row.Version, row.SourceCardJson }).ToArrayAsync();
            var storedRules = await db.TavernRegexSettings.AsNoTracking().Where(row => row.OwnerSubject == subject || row.OwnerSubject == peerSubject)
                .OrderBy(row => row.OwnerSubject).ThenBy(row => row.TargetId)
                .Select(row => new { row.OwnerSubject, row.TargetId, row.Version, row.Enabled, row.ScriptsJson }).ToArrayAsync();
            return JsonSerializer.Serialize(new { values, auditIds, storedCards, storedRules });
        }
    }
}
