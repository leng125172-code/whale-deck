using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Api.Middleware;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private const string CookieName = "tavern-test-session";
    private const string CsrfHeader = "X-XSRF-TOKEN";
    private static readonly string[] EditedCardTags = ["新标签", "同伴"];

    [NativeTavernPostgresFact]
    public async Task HttpUsesBffSessionSameOriginCsrfAndCurrentOwnership()
    {
        var directory = new Directory();
        var links = new CardLinkFixture();
        var previewClock = new ImportPreviewClock();
        var keywordScanGate = new WorldKeywordReadGate();
        var protection = new EphemeralDataProtectionProvider();
        var storage = new MemoryBffSessionStorage(TimeProvider.System);
        var tickets = new ServerSideTicketStore(storage, protection, TimeProvider.System);
        var format = new TicketDataFormat(protection.CreateProtector("tavern-http"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddDbContext<PlatformDbContext>(options =>
            options.UseNpgsql(Connection(), npgsql => npgsql.EnableRetryOnFailure(3)).AddInterceptors(keywordScanGate));
        builder.Services.AddSingleton(TimeProvider.System);
        var macroClock = new TimeMacroClock();
        builder.Services.AddSingleton(new TavernTimeOperations(macroClock, new TavernTimeFormatterFactory()));
        builder.Services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
        builder.Services.AddSingleton<ILoginSessionRegistry>(storage);
        builder.Services.AddSingleton(new TavernAccessPolicy(UseGroup.ToString("D"), TransferGroup.ToString("D")));
        builder.Services.AddSingleton<ITavernCardLinkSource>(links);
        builder.Services.AddScoped<ITavernCharacterRepository, TavernCharacterRepository>();
        builder.Services.AddScoped<TavernCharacters>();
        builder.Services.AddScoped<ITavernConversationRepository, TavernConversationRepository>();
        builder.Services.AddScoped<TavernConversations>();
        builder.Services.AddSingleton<ITavernTextTokenizer, TavernTextTokenizer>();
        builder.Services.AddScoped<TavernContext>();
        builder.Services.AddScoped<ITavernPromptRepository, TavernPromptRepository>();
        builder.Services.AddScoped<TavernPrompts>();
        builder.Services.AddScoped<ITavernTemplateRepository, TavernTemplateRepository>();
        builder.Services.AddScoped<ITavernStorySyntaxParser, TavernStorySyntaxParser>();
        builder.Services.AddScoped<TavernTemplateSettingsService>();
        builder.Services.AddSingleton(new AiProviderPolicy(TransferGroup.ToString("D"), null));
        builder.Services.AddSingleton<IAiCredentialProtector>(new WhaleDeck.Infrastructure.Ai.AiCredentialProtector(protection));
        builder.Services.AddScoped<IAiProviderRepository, AiProviderRepository>();
        builder.Services.AddScoped<AiProviderRegistryService>();
        builder.Services.AddSingleton<ITavernTemplateCatalog, TavernBuiltinTemplateCatalog>();
        builder.Services.AddScoped<TavernTemplateCatalogService>();
        builder.Services.AddScoped<ITavernAuthorNoteRepository, TavernAuthorNoteRepository>();
        builder.Services.AddScoped<TavernAuthorNotes>();
        builder.Services.AddScoped<ITavernPersonaRepository, TavernPersonaRepository>();
        builder.Services.AddScoped<TavernPersonas>();
        builder.Services.AddScoped<ITavernWorldBookRepository, TavernWorldBookRepository>();
        builder.Services.AddScoped<TavernWorldBooks>();
        builder.Services.AddScoped<ITavernWorldBookBindingRepository, TavernWorldBookBindingRepository>();
        builder.Services.AddScoped<TavernWorldBookBindings>();
        builder.Services.AddScoped<ITavernWorldScanSettingsRepository, TavernWorldScanSettingsRepository>();
        builder.Services.AddScoped<TavernWorldScanSettingsService>();
        builder.Services.AddSingleton<ITavernWorldKeywordRuntimeFactory, TavernWorldKeywordRuntimeFactory>();
        builder.Services.AddScoped<TavernWorldKeywordScan>();
        builder.Services.AddSingleton<ITavernRegexRuntimeFactory, TavernRegexRuntimeFactory>();
        builder.Services.AddScoped<ITavernRegexSettingsRepository, TavernRegexSettingsRepository>();
        builder.Services.AddScoped<TavernRegexSettingsService>();
        builder.Services.AddScoped<ITavernCharacterWorldBookRepository, TavernCharacterWorldBookRepository>();
        builder.Services.AddScoped<TavernCharacterWorldBooks>();
        builder.Services.AddSingleton(_ => new TavernCardImportPreviews(previewClock));
        builder.Services.AddScoped<TerminalCookieIdentity>();
        builder.Services.AddAuthentication(CookieScheme).AddCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.TicketDataFormat = format;
            options.SessionStore = tickets;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery(options => options.HeaderName = CsrfHeader);
        builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
            .AddApplicationPart(typeof(TavernCharactersController).Assembly);
        await using var app = builder.Build();
        app.UseExceptionHandler(error => error.Run(TraceAndErrors.WriteProblemAsync));
        app.UseAuthentication();
        app.Use(SameOriginWriteProtection.InvokeAsync);
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapControllers();
        app.MapGet("/test/csrf", (IAntiforgery antiforgery, HttpContext context) =>
            Results.Json(new CsrfToken(antiforgery.GetAndStoreTokens(context).RequestToken!))).RequireAuthorization();
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync();
        await app.StartAsync();
        var origin = new Uri(Assert.Single(app.Urls));
        using var anonymous = new HttpClient { BaseAddress = origin };
        using var owner = await TavernClient(origin, "tavern-http-owner", tickets, format);
        using var other = await TavernClient(origin, "tavern-http-other", tickets, format);
        using var denied = await TavernClient(origin, "tavern-c", tickets, format);
        using var transferPeer = await TavernClient(origin, "tavern-http-transfer-peer", tickets, format);
        var id = Guid.NewGuid();
        var path = "/api/v1/tavern/characters/" + id.ToString("D");
        var command = new SaveTavernCharacter(0, new("角色", "私有", null, null, null, [], null));
        owner.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
        using (var response = await anonymous.GetAsync(path))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, command))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var csrf = Assert.IsType<CsrfToken>(await owner.GetFromJsonAsync<CsrfToken>("/test/csrf"));
        owner.DefaultRequestHeaders.Add(CsrfHeader, csrf.Token);
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            crossOrigin.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(crossOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await owner.PutAsJsonAsync(path, command))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(id, (await response.Content.ReadFromJsonAsync<TavernCharacter>())!.Id);
        }
        using (var response = await other.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var concurrent = await Task.WhenAll(
            owner.PutAsJsonAsync(path, new SaveTavernCharacter(1, command.Draft with { Name = "甲" })),
            owner.PutAsJsonAsync(path, new SaveTavernCharacter(1, command.Draft with { Name = "乙" })));
        try
        {
            Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal(2L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);
        }
        finally
        {
            foreach (var response in concurrent) response.Dispose();
        }
        using (var response = await other.GetAsync(path + "/card"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await VerifyCardRoundTrip(owner, path);
        await VerifyLibrary(owner, other);
        await VerifyLibraryLayout(owner, other);
        await VerifyBatchTagOperations(owner);
        await VerifyPngRoundTrip(owner, other, transferPeer);
        await VerifyAvatar(owner, other, anonymous, denied, directory);
        await VerifyCardLink(owner, other, transferPeer, directory, links);
        await VerifyCharxRoundTrip(owner, other, transferPeer, links);
        using var secondOwnerSession = await TavernClient(origin, "tavern-http-owner", tickets, format);
        var secondCsrf = Assert.IsType<CsrfToken>(await secondOwnerSession.GetFromJsonAsync<CsrfToken>("/test/csrf"));
        secondOwnerSession.DefaultRequestHeaders.Add(CsrfHeader, secondCsrf.Token);
        secondOwnerSession.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
        await VerifyImportPreview(owner, secondOwnerSession, transferPeer, links, directory, previewClock);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyCharacterTokens(owner, other, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyConversations(owner, secondOwnerSession, other, denied, anonymous,
                scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyChatBranches(owner, secondOwnerSession, other,
                scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await VerifyChatArchives(owner, secondOwnerSession, other, anonymous, denied);
        await VerifyForeignChatImports(owner, other);
        await VerifySwipes(owner, secondOwnerSession, other);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyContext(owner, secondOwnerSession, other, anonymous, denied,
                scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await VerifyPrompts(owner, secondOwnerSession, other, anonymous, denied);
        await VerifyAuthorNotes(owner, secondOwnerSession, other, anonymous, denied, directory);
        await VerifyTemplates(owner, secondOwnerSession, other, anonymous, denied, directory);
        await VerifyAiProviderRegistry(owner, secondOwnerSession, other, transferPeer, anonymous, denied, directory);
        await VerifyCharacterAuthorNotes(owner, secondOwnerSession, other, anonymous, denied, directory);
        await VerifyPromptOverrides(owner, secondOwnerSession, other);
        // Other native fixtures legitimately save Personas for independent subjects in this database.
        // Compare only this scenario's new events, without filtering by the expected owner:
        // a wrong-actor write during this scenario must still fail the assertion below.
        Guid[] earlierPersonaAudits;
        await using (var scope = app.Services.CreateAsyncScope())
            earlierPersonaAudits = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().AuditEvents.AsNoTracking()
                .Where(row => row.Action == "tavern.persona.save" || row.Action == "tavern.chat.sync-persona")
                .Select(row => row.Id).ToArrayAsync();
        await VerifyPersonas(owner, secondOwnerSession, other, anonymous, denied);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().AuditEvents.AsNoTracking()
                .Where(row => (row.Action == "tavern.persona.save" || row.Action == "tavern.chat.sync-persona") &&
                    !earlierPersonaAudits.Contains(row.Id)).ToArrayAsync();
            Assert.Contains(audit, row => row.Action == "tavern.persona.save");
            Assert.Contains(audit, row => row.Action == "tavern.chat.sync-persona");
            Assert.All(audit, row => { Assert.Equal("tavern-http-owner", row.ActorSubject); Assert.Null(row.DetailJson); });
        }
        await VerifyPersonaAvatars(owner, other, anonymous, denied, directory);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var audit = await db.AuditEvents.AsNoTracking().Where(row => row.Action.StartsWith("tavern.persona.avatar-"))
                .ToArrayAsync();
            Assert.NotEmpty(audit);
            Assert.All(audit, row => { Assert.Null(row.DetailJson); Assert.True(Guid.TryParse(row.TargetId, out _)); });
            Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_persona_avatars WHERE owner_subject = 'tavern-http-other'").SingleAsync());
        }
        await VerifyPersonaBindings(owner, other, anonymous, denied);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyPersonaCommitDenial(scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().AuditEvents.AsNoTracking()
                .Where(row => row.Action == "tavern.persona.enter" || row.Action == "tavern.persona.chat-bind").ToArrayAsync();
            Assert.NotEmpty(audit);
            Assert.All(audit, row => { Assert.Equal("tavern-conversation", row.TargetType); Assert.Null(row.DetailJson); Assert.True(Guid.TryParse(row.TargetId, out _)); });
        }
        await VerifyPersonaBackups(owner, other, anonymous, denied);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyWorldBooks(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyWorldBookBindings(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyCharacterWorldBooks(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyPersonaWorldBookBackups(owner, other, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyWorldKeywordScan(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>(), keywordScanGate);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyWorldFilters(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        using (var sourceOrderOwner = await TavernClient(origin, "tavern-http-source-order", tickets, format))
        {
            sourceOrderOwner.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
            var orderCsrf = (await sourceOrderOwner.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
            sourceOrderOwner.DefaultRequestHeaders.Add(CsrfHeader, orderCsrf.Token);
            await VerifyWorldSourceOrder(sourceOrderOwner);
            await using var settingsScope = app.Services.CreateAsyncScope();
            await VerifyWorldActivationSettings(sourceOrderOwner, other, anonymous, denied,
                settingsScope.ServiceProvider.GetRequiredService<PlatformDbContext>());
            await VerifyWorldEntryOptions(sourceOrderOwner, other,
                settingsScope.ServiceProvider.GetRequiredService<PlatformDbContext>());
            await VerifyRegexSettings(sourceOrderOwner, other, anonymous, denied,
                settingsScope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        }
        await VerifyCardRegexHttp(owner, other, anonymous);
        using (var regexOwner = await TavernClient(origin, "tavern-http-regex-permissions", tickets, format))
        using (var regexPeer = await TavernClient(origin, "tavern-http-regex-permissions-peer", tickets, format))
        using (var regexDenied = await TavernClient(origin, "tavern-c", tickets, format))
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyRegexPermissionMatrix(regexOwner, regexPeer, anonymous, regexDenied, directory,
                scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyPersonaConversions(owner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().AuditEvents.AsNoTracking()
                .Where(row => row.Action == "tavern.persona.backup" || row.Action == "tavern.persona.restore").ToArrayAsync();
            Assert.Contains(audit, row => row.Action == "tavern.persona.backup");
            Assert.Contains(audit, row => row.Action == "tavern.persona.restore");
            Assert.All(audit, row => { Assert.Equal("tavern-persona", row.TargetType); Assert.Equal("settings", row.TargetId); Assert.Null(row.DetailJson); });
        }
        await VerifyIdentityMacros(owner, other, anonymous, denied);
        await using (var scope = app.Services.CreateAsyncScope())
            await VerifyHistoryMacros(owner, secondOwnerSession, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
        using (var textOwner = await TavernClient(origin, "tavern-http-text-macros", tickets, format))
        await using (var scope = app.Services.CreateAsyncScope())
        {
            textOwner.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
            textOwner.DefaultRequestHeaders.Add(CsrfHeader, (await textOwner.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Token);
            await VerifyTextMacros(textOwner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
            await VerifyChoiceMacros(textOwner, other, anonymous, denied, scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
            await VerifyTimeMacroOperations(textOwner, other, anonymous, denied,
                scope.ServiceProvider.GetRequiredService<PlatformDbContext>(), macroClock);
        }
        directory.RevokedSubject = "tavern-http-owner";
        using (var response = await owner.GetAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync("/api/v1/ai/conversations"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync("/api/v1/tavern/personas"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync("/api/v1/tavern/personas/backup"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync("/api/v1/tavern/worldbooks"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync("/api/v1/tavern/prompts"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static async Task VerifyLibrary(HttpClient owner, HttpClient other)
    {
        const string list = "/api/v1/tavern/characters";
        var warm = Guid.NewGuid();
        var quiet = Guid.NewGuid();
        var draft = new TavernCharacterDraft("Library Warm", "", "", "", "", [], "",
            new(EmbeddedTags: ["portable"]));
        using (var response = await owner.PutAsJsonAsync(PathFor(warm), new SaveTavernCharacter(0, draft)))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(PathFor(quiet),
            new SaveTavernCharacter(0, draft with { Name = "Library Quiet" })))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var update = new SaveTavernCharacterOrganization(1, true, ["Cozy", "100%_tag"]);
        using (var response = await owner.PutAsJsonAsync(PathFor(warm) + "/organization", update))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var value = (await response.Content.ReadFromJsonAsync<TavernCharacter>())!;
            Assert.True(value.Organization.Favorite);
            Assert.Equal(update.Tags, value.Organization.Tags);
            Assert.Equal(2L, value.Version);
        }
        using (var response = await owner.PutAsJsonAsync(PathFor(quiet) + "/organization",
            new SaveTavernCharacterOrganization(1, false, ["cozy", "quiet"])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var stale = await owner.PutAsJsonAsync(PathFor(warm) + "/organization", update))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var unchanged = await owner.PutAsJsonAsync(PathFor(warm) + "/organization", update with { ExpectedVersion = 2 }))
        {
            Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
            Assert.Equal(2L, (await unchanged.Content.ReadFromJsonAsync<TavernCharacter>())!.Version);
        }

        async Task<TavernCharacterPage> Read(string query) =>
            (await owner.GetFromJsonAsync<TavernCharacterPage>(list + "?" + query))!;
        foreach (var (query, first) in new[]
        {
            ("search=Library&sort=name-descending", warm), ("search=Library&sort=oldest", warm),
            ("search=Library&sort=newest", quiet), ("search=Library&sort=favorites", warm)
        })
        {
            var page = await Read(query + "&take=1");
            Assert.Equal(first, Assert.Single(page.Items).Id);
            Assert.Equal(1, page.NextOffset);
            Assert.NotEqual(first, Assert.Single((await Read(query + "&take=1&offset=1")).Items).Id);
        }
        Assert.Equal(warm, Assert.Single((await Read("includeTags=COZY&excludeTags=quiet")).Items).Id);
        using (var filtered = await owner.PostAsJsonAsync(list + "/search",
            new TavernCharacterListQuery(IncludeTags: ["COZY"], ExcludeTags: ["quiet"])))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            Assert.Equal(warm, Assert.Single((await filtered.Content.ReadFromJsonAsync<TavernCharacterPage>())!.Items).Id);
        }
        Assert.Equal(warm, Assert.Single((await Read("includeTags=COZY&includeTags=100%25_tag")).Items).Id);
        Assert.Equal(warm, Assert.Single((await Read("search=100%25_&favoritesOnly=true")).Items).Id);
        Assert.Equal(warm, Assert.Single((await Read("search=Library&favoritesOnly=true")).Items).Id);
        Assert.Equal("Cozy", Assert.Single((await owner.GetFromJsonAsync<string[]>(list + "/tags?search=COZ"))!), ignoreCase: true);
        Assert.Empty((await other.GetFromJsonAsync<string[]>(list + "/tags?search=COZ"))!);
        using (var hidden = await other.GetAsync(PathFor(warm)))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var conflicting = await owner.GetAsync(list + "?includeTags=Cozy&excludeTags=cozy"))
            Assert.Equal(HttpStatusCode.BadRequest, conflicting.StatusCode);

        using var replacement = new StringContent("""
            {"name":"Library Replacement","description":"","personality":"","scenario":"","first_mes":"","mes_example":"","tags":["shared"]}
            """, Encoding.UTF8, "application/json");
        using (var response = await owner.PutAsync(PathFor(warm) + "/card?expectedVersion=2", replacement))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var replaced = (await response.Content.ReadFromJsonAsync<TavernCharacter>())!;
            Assert.Equal(update.Tags, replaced.Organization.Tags);
            Assert.Equal("shared", Assert.Single(replaced.Draft.Metadata!.EmbeddedTags!));
        }
        var copy = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(PathFor(warm) + "/copies", new CopyTavernCharacter(copy, 3, "Library Copy")))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(PathFor(copy) + "/organization", new SaveTavernCharacterOrganization(1, false, [])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(warm, Assert.Single((await Read("search=Library&favoritesOnly=true")).Items).Id);
        using var exported = JsonDocument.Parse(await owner.GetStringAsync(PathFor(warm) + "/card"));
        Assert.Equal("shared", Assert.Single(exported.RootElement.GetProperty("data").GetProperty("tags").EnumerateArray()).GetString());
        await VerifyLibraryManagement(owner, other, warm, quiet, draft);
    }

    private static async Task VerifyLibraryManagement(HttpClient owner, HttpClient other, Guid warm, Guid quiet,
        TavernCharacterDraft draft)
    {
        const string list = "/api/v1/tavern/characters";
        const string batch = list + "/organization";
        const string change = list + "/tags/change";
        var originalWarm = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(warm)))!;
        var originalQuiet = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(quiet)))!;
        var peerToken = Assert.IsType<CsrfToken>(await other.GetFromJsonAsync<CsrfToken>("/test/csrf"));
        async Task<HttpResponseMessage> WritePeer(string path, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            request.Headers.Add(CsrfHeader, peerToken.Token);
            return await other.SendAsync(request);
        }
        var otherId = Guid.NewGuid();
        using (var created = await WritePeer(PathFor(otherId), new SaveTavernCharacter(0, draft)))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using (var tagged = await WritePeer(PathFor(otherId) + "/organization",
            new SaveTavernCharacterOrganization(1, false, ["COZY"])))
            Assert.Equal(HttpStatusCode.OK, tagged.StatusCode);
        TavernCharacterReference[] references = [new(warm, originalWarm.Version), new(quiet, originalQuiet.Version)];
        var command = new OrganizeTavernCharacters(references, true, ["Grouped"], ["100%_tag"]);
        using (var stale = await owner.PostAsJsonAsync(batch, command with { Characters = [references[0], new(quiet, 1)] }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var foreign = await owner.PostAsJsonAsync(batch, command with { Characters = [references[0], new(otherId, 2)] }))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using (var duplicate = await owner.PostAsJsonAsync(batch, command with { Characters = [references[0], references[0]] }))
            Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        using (var overlap = await owner.PostAsJsonAsync(batch, command with { AddTags = ["GROUPED"], RemoveTags = ["grouped"] }))
            Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);
        using (var overflow = await owner.PostAsJsonAsync(batch, command with
        {
            AddTags = Enumerable.Range(1, 64).Select(index => $"extra-{index}").ToArray()
        }))
            Assert.Equal(HttpStatusCode.BadRequest, overflow.StatusCode);
        Assert.Equal(originalWarm.Version, (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(warm)))!.Version);
        Assert.Equal(originalQuiet.Version, (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(quiet)))!.Version);

        using var response = await owner.PostAsJsonAsync(batch, command);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<TavernCharacterSummary[]>())!;
        Assert.Equal(2, saved.Length);
        Assert.All(saved, row => Assert.True(row.Organization.Favorite));
        var savedWarm = Assert.Single(saved, row => row.Id == warm);
        Assert.Equal(originalWarm.Version + 1, savedWarm.Version);
        Assert.Equal(originalWarm.UpdatedAtUtc, savedWarm.UpdatedAtUtc);
        string[] expectedTags = ["Cozy", "Grouped"];
        Assert.Equal(expectedTags, savedWarm.Organization.Tags);
        var updatedVersions = saved.Select(row => new TavernCharacterReference(row.Id, row.Version)).ToArray();
        using (var noOp = await owner.PostAsJsonAsync(batch, command with { Characters = updatedVersions }))
        {
            Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);
            Assert.Equal(savedWarm.Version, Assert.Single((await noOp.Content.ReadFromJsonAsync<TavernCharacterSummary[]>())!,
                row => row.Id == warm).Version);
        }

        using (var renamed = await owner.PostAsJsonAsync(change,
            new ChangeTavernLibraryTag("coZY", "quiet", new(warm, savedWarm.Version))))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            var result = (await renamed.Content.ReadFromJsonAsync<TavernLibraryTagResult>())!;
            Assert.Equal(2, result.Affected);
            Assert.Equal(warm, result.UpdatedCharacter!.Id);
            Assert.Equal(savedWarm.Version + 1, result.UpdatedCharacter.Version);
            expectedTags = ["quiet", "Grouped"];
            Assert.Equal(expectedTags, result.UpdatedCharacter.Organization.Tags);
        }
        var quietAfterRename = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(quiet)))!;
        Assert.Equal(expectedTags, quietAfterRename.Organization.Tags);
        Assert.Equal("COZY", Assert.Single((await other.GetFromJsonAsync<TavernCharacter>(PathFor(otherId)))!.Organization.Tags));
        using (var removed = await owner.PostAsJsonAsync(change, new ChangeTavernLibraryTag("Grouped", null, new(warm, 1))))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
            var result = (await removed.Content.ReadFromJsonAsync<TavernLibraryTagResult>())!;
            Assert.Equal(2, result.Affected);
            Assert.Null(result.UpdatedCharacter);
        }
        var after = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(warm)))!;
        Assert.Equal("quiet", Assert.Single(after.Organization.Tags));
        Assert.Equal("shared", Assert.Single(after.Draft.Metadata!.EmbeddedTags!));
        Assert.Equal(originalWarm.Draft.Name, after.Draft.Name);
        Assert.Equal(originalWarm.UpdatedAtUtc, after.UpdatedAtUtc);

        references = [new(warm, after.Version), new(quiet, quietAfterRename.Version + 1)];
        var competing = await Task.WhenAll(
            owner.PostAsJsonAsync(batch, new OrganizeTavernCharacters(references, false, ["Evening"], null)),
            owner.PostAsJsonAsync(batch, new OrganizeTavernCharacters(references, false, ["Morning"], null)));
        try
        {
            Assert.Single(competing, update => update.StatusCode == HttpStatusCode.OK);
            Assert.Single(competing, update => update.StatusCode == HttpStatusCode.Conflict);
            var left = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(warm)))!;
            var right = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(quiet)))!;
            Assert.Equal(left.Organization.Tags, right.Organization.Tags);
            Assert.Equal(2, left.Organization.Tags.Length);
            Assert.False(left.Organization.Favorite);
            Assert.False(right.Organization.Favorite);
        }
        finally
        {
            foreach (var update in competing) update.Dispose();
        }
    }

    private static async Task VerifyCardRoundTrip(HttpClient owner, string path)
    {
        using var source = new StringContent("""
            {"spec":"chara_card_v2","spec_version":"2.0","outer":17,"data":{
              "name":"导入角色","description":"私有内容","personality":"","scenario":"","first_mes":"你好","mes_example":"",
              "alternate_greetings":["请坐"],"creator":"本地夹具","character_version":"1.0","creator_notes":"**初始备注**",
              "tags":["原始标签"],"extensions":{"fixture":{"nested":[true,1]}},"unknown_field":"保留",
              "system_prompt":"卡主 {{original}}","post_history_instructions":"卡后 {{original}}"
            }}
            """, Encoding.UTF8, "application/json");
        using (var response = await owner.PutAsync(path + "/card?expectedVersion=2", source))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var saved = Assert.IsType<TavernCharacter>(await response.Content.ReadFromJsonAsync<TavernCharacter>());
            Assert.Equal(3L, saved.Version);
            Assert.Equal("导入角色", saved.Draft.Name);
            Assert.Equal("本地夹具", saved.Draft.Metadata!.Creator);
            Assert.Equal("1.0", saved.Draft.Metadata.CharacterVersion);
            Assert.Equal("**初始备注**", saved.Draft.Metadata.CreatorNotes);
            Assert.Equal("卡主 {{original}}", saved.Draft.Metadata.SystemPrompt);
            Assert.Equal("卡后 {{original}}", saved.Draft.Metadata.PostHistoryInstructions);
            Assert.Equal("原始标签", Assert.Single(saved.Draft.Metadata.EmbeddedTags!));
        }
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacter(3,
            new("改名后", "私有内容", "", "", "你好", ["请坐"], ""))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var exported = await owner.GetAsync(path + "/card");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("attachment", exported.Content.Headers.ContentDisposition!.DispositionType);
        using var card = JsonDocument.Parse(await exported.Content.ReadAsStringAsync());
        var data = card.RootElement.GetProperty("data");
        Assert.Equal(17, card.RootElement.GetProperty("outer").GetInt32());
        Assert.Equal("改名后", data.GetProperty("name").GetString());
        Assert.Equal("本地夹具", data.GetProperty("creator").GetString());
        Assert.Equal("**初始备注**", data.GetProperty("creator_notes").GetString());
        Assert.Equal("保留", data.GetProperty("unknown_field").GetString());
        Assert.True(data.GetProperty("extensions").GetProperty("fixture").GetProperty("nested")[0].GetBoolean());
        using var invalid = new StringContent("""
            {"name":"甲","name":"乙","description":"","personality":"","scenario":"","first_mes":"","mes_example":""}
            """, Encoding.UTF8, "application/json");
        using (var response = await owner.PutAsync(path + "/card?expectedVersion=4", invalid))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var current = (await owner.GetFromJsonAsync<TavernCharacter>(path))!;
        Assert.Equal(4L, current.Version);
        var updatedDraft = current.Draft with
        {
            Metadata = new(CharacterVersion: "2.1", CreatorNotes: "", EmbeddedTags: [" 新标签 ", "同伴"])
        };
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacter(4, updatedDraft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var duplicate = updatedDraft with { Metadata = new(EmbeddedTags: ["Cozy", " cozy "]) };
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacter(5, duplicate)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("TAVERN_CHARACTER_TAGS_INVALID", problem.RootElement.GetProperty("code").GetString());
        }
        Assert.Equal(5L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);

        var png = PngChunks(await owner.GetByteArrayAsync(path + "/card.png"));
        var text = Encoding.ASCII.GetString(png.Single(chunk => chunk.Type == "tEXt").Payload);
        Assert.StartsWith("chara\0", text);
        var charx = ReadCharx(await owner.GetByteArrayAsync(path + "/card.charx"));
        foreach (var payload in new[] { await owner.GetByteArrayAsync(path + "/card"), Convert.FromBase64String(text[6..]), charx["card.json"] })
        {
            using var revised = JsonDocument.Parse(payload);
            var fields = revised.RootElement.GetProperty("data");
            Assert.Equal("本地夹具", fields.GetProperty("creator").GetString());
            Assert.Equal("2.1", fields.GetProperty("character_version").GetString());
            Assert.Equal("", fields.GetProperty("creator_notes").GetString());
            Assert.Equal(EditedCardTags, fields.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
            Assert.Equal("保留", fields.GetProperty("unknown_field").GetString());
            Assert.Equal("卡主 {{original}}", fields.GetProperty("system_prompt").GetString());
            Assert.Equal("卡后 {{original}}", fields.GetProperty("post_history_instructions").GetString());
        }

        var copyId = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + "/copies", new CopyTavernCharacter(copyId, 5, "资料副本")))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var copied = (await owner.GetFromJsonAsync<TavernCharacter>(PathFor(copyId)))!.Draft.Metadata!;
        Assert.Equal("本地夹具", copied.Creator);
        Assert.Equal("2.1", copied.CharacterVersion);
        Assert.Equal(EditedCardTags, copied.EmbeddedTags);
        Assert.Equal("卡主 {{original}}", copied.SystemPrompt);
        Assert.Equal("卡后 {{original}}", copied.PostHistoryInstructions);
        var copyPath = PathFor(copyId);
        var copy = (await owner.GetFromJsonAsync<TavernCharacter>(copyPath))!;
        using (var response = await owner.PutAsJsonAsync(copyPath, new SaveTavernCharacter(copy.Version,
            copy.Draft with { Metadata = new(SystemPrompt: "") })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cleared = (await owner.GetFromJsonAsync<TavernCharacter>(copyPath))!.Draft.Metadata!;
        Assert.Equal("", cleared.SystemPrompt);
        Assert.Equal("卡后 {{original}}", cleared.PostHistoryInstructions);
    }

    [Fact]
    public void LegacyJsonCardExportsAsV2WithUnknownFieldsPreserved()
    {
        using var legacy = JsonDocument.Parse("""
            {"name":"旧角色","description":"描述","personality":"","scenario":"","first_mes":"你好","mes_example":"",
              "custom_data":{"array":[1,"值"]}}
            """);
        var source = TavernCharacterCard.Read(legacy.RootElement);
        using var converted = JsonDocument.Parse(TavernCharacterCard.Write(source.Draft, source.SourceJson));
        Assert.Equal("chara_card_v2", converted.RootElement.GetProperty("spec").GetString());
        var data = converted.RootElement.GetProperty("data");
        Assert.Equal("旧角色", data.GetProperty("name").GetString());
        Assert.Equal("值", data.GetProperty("custom_data").GetProperty("array")[1].GetString());
        Assert.Empty(data.GetProperty("extensions").EnumerateObject());
        Assert.Empty(data.GetProperty("alternate_greetings").EnumerateArray());
    }

    [Fact]
    public void MetadataEditPreservesLegacyFieldsWithinTheRetainedCardBudget()
    {
        var oldNotes = new string('x', 40000);
        var source = JsonSerializer.Serialize(new { creator_notes = oldNotes, custom = 1 });
        var edited = TavernCharacterCard.UpdateMetadata(source, new(Creator: "作者"));
        Assert.Equal(oldNotes, TavernCharacterCard.ReadMetadata(edited)!.CreatorNotes);
        Assert.Equal("作者", TavernCharacterCard.ReadMetadata(edited)!.Creator);
        using var document = JsonDocument.Parse(edited!);
        Assert.Equal(1, document.RootElement.GetProperty("custom").GetInt32());
        var nearLimit = JsonSerializer.Serialize(new { custom = new string('z', 510 * 1024) });
        Assert.Throws<ArgumentException>(() => TavernCharacterCard.UpdateMetadata(nearLimit, new(CreatorNotes: new string('y', 4000))));
    }

    [Fact]
    public void LegacyDepthBudgetLeavesRoomForV2Envelope()
    {
        static string Legacy(int nested) => """
            {"name":"角色","description":"","personality":"","scenario":"","first_mes":"","mes_example":"","extra":
            """ + new string('[', nested) + "0" + new string(']', nested) + "}";
        using var accepted = JsonDocument.Parse(Legacy(30));
        var card = TavernCharacterCard.Read(accepted.RootElement);
        using var roundTrip = JsonDocument.Parse(TavernCharacterCard.Write(card.Draft, card.SourceJson));
        Assert.Equal("角色", TavernCharacterCard.Read(roundTrip.RootElement).Draft.Name);
        using var tooDeep = JsonDocument.Parse(Legacy(31));
        Assert.Throws<ArgumentException>(() => TavernCharacterCard.Read(tooDeep.RootElement));
    }

    private static async Task<HttpClient> TavernClient(Uri origin, string subject, ServerSideTicketStore store, TicketDataFormat format)
    {
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], CookieScheme)),
            new() { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, CookieScheme);
        var key = await store.StoreAsync(ticket);
        var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", key)], CookieScheme)), new(), CookieScheme);
        var cookies = new CookieContainer();
        cookies.Add(origin, new Cookie(CookieName, format.Protect(reference)));
        return new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = origin };
    }

    public sealed record CsrfToken(string Token);
}
