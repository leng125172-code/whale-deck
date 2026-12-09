using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernPersonaTests
{
    [Fact]
    public void ConversionRequiresAnExplicitMacroDecisionAndSwapsWithoutIntermediatePlaceholders()
    {
        var source = new TavernPersonaConversionSource(Guid.NewGuid(), 1, "Name", "{{CHAR}} {{User}} {{personaChar}} {{character}}", false);
        Assert.Throws<InvalidOperationException>(() => TavernPersonaConversions.Create(source, Guid.NewGuid(), null));
        Assert.Equal(source.Description, TavernPersonaConversions.Create(source, Guid.NewGuid(), false).Description);
        Assert.Equal("{{user}} {{char}} {{personaChar}} {{character}}", TavernPersonaConversions.Create(source, Guid.NewGuid(), true).Description);
        Assert.False(TavernPersonaConversions.HasMacros("{{character}} {{userName}}"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":2,\"draft\":{\"personas\":[]}}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"draft\":{\"personas\":[]},\"images\":[]}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"draft\":{\"personas\":[],\"chatBindings\":[]}}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"SchemaVersion\":1,\"draft\":{\"personas\":[]}}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"draft\":{\"personas\":[],\"activeId\":null,\"activeID\":null}}")]
    [InlineData("{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"draft\":null}")]
    public void UnsupportedOrAmbiguousBackupsAreRejected(string json)
    {
        using var input = JsonDocument.Parse(json);
        Assert.Throws<ArgumentException>(() => TavernPersonas.ParseBackup(input.RootElement));
    }

    [Fact]
    public void EmptyBackupIsAnExplicitReplacementAndOversizedInputIsRejected()
    {
        const string json = "{\"format\":\"whaledeck.personas\",\"schemaVersion\":1,\"draft\":{\"personas\":[],\"activeId\":null,\"defaultId\":null}}";
        using var input = JsonDocument.Parse(json);
        var empty = TavernPersonas.ParseBackup(input.RootElement);
        Assert.Empty(empty.Personas!); Assert.Empty(empty.CharacterConnections!); Assert.False(empty.AutoLock); Assert.False(empty.AllowMultipleCharacterConnections);
        using var oversized = JsonDocument.Parse(json[..^1] + ",\"padding\":\"" + new string('x', TavernPersonas.MaximumBackupBytes) + "\"}");
        Assert.Throws<ArgumentException>(() => TavernPersonas.ParseBackup(oversized.RootElement));
    }

    [Fact]
    public void WorldBookBackupRequiresOneExplicitDecisionPerPersonaAndRetainsNoBookBody()
    {
        var id = Guid.NewGuid();
        var persona = new TavernPersona(id, "旅人", "", "", "prompt", 0, "system");
        var draft = new TavernPersonaDraft([persona], id, null);
        var reference = new TavernPersonaWorldBookReference(id, Guid.NewGuid());
        JsonElement Encode(int schema, TavernPersonaWorldBookReference[]? references) =>
            JsonSerializer.SerializeToElement(new TavernPersonaBackup("whaledeck.personas", schema, draft, references), JsonSerializerOptions.Web);
        foreach (var invalid in new[] { Encode(1, [reference]), Encode(2, null), Encode(2, []),
            Encode(2, [reference, reference]), Encode(2, [reference with { PersonaId = Guid.NewGuid() }]),
            Encode(2, [reference with { BookId = Guid.Empty }]) })
            Assert.Throws<ArgumentException>(() => TavernPersonas.ParseConfigurationBackup(invalid));
        Assert.Equal(reference, Assert.Single(TavernPersonas.ParseConfigurationBackup(Encode(2, [reference])).WorldBooks!));
        Assert.Null(Assert.Single(TavernPersonas.ParseConfigurationBackup(Encode(2, [reference with { BookId = null }])).WorldBooks!).BookId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":true}")]
    [InlineData("{\"name\":17}")]
    [InlineData("{\"name\":{}}")]
    [InlineData("{\"name\":[]}")]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\"\\u0000private\"}")]
    public void ImportedMetadataCannotBecomeAnInvalidDisplayIdentity(string source) =>
        Assert.Null(TavernChatJsonl.ReadIdentity(source));

    [Fact]
    public void ImportedNamesHaveNoPersonaAuthority()
    {
        var identity = TavernChatJsonl.ReadIdentity("{\"name\":\"旧名字\",\"persona_id\":\"foreign\"}")!;
        Assert.Equal("旧名字", identity.Name);
        Assert.Null(identity.Id);
        Assert.Equal(0, identity.SettingsVersion);
        Assert.Null(TavernChatJsonl.ReadIdentity("{\"name\":\"" + new string('x', 121) + "\"}"));
    }

    [Fact]
    public void SelectionUsesExplicitVersionAndDefaultOnlyAsFallback()
    {
        var first = new TavernPersona(Guid.NewGuid(), "First", "", "", "prompt", 2, "system");
        var last = first with { Id = Guid.NewGuid(), Name = "Last" };
        var settings = new TavernPersonaSettings(4, new([first, last], first.Id, last.Id));
        Assert.Equal(first.Id, TavernPersonas.Resolve(settings)!.Id);
        Assert.Equal(last.Id, TavernPersonas.Resolve(settings with { Draft = settings.Draft with { ActiveId = null } })!.Id);
        Assert.Equal(last.Id, TavernPersonas.Resolve(settings, new(last.Id, 4))!.Id);
        Assert.Null(TavernPersonas.Resolve(settings, new(null, 4)));
        Assert.Throws<InvalidOperationException>(() => TavernPersonas.Resolve(settings, new(first.Id, 3)));
        Assert.Throws<KeyNotFoundException>(() => TavernPersonas.Resolve(settings, new(Guid.NewGuid(), 4)));
        Assert.Null(TavernPersonas.Resolve(TavernPersonas.Empty));
    }

    [Fact]
    public void InvalidUnicodeIsRejectedBeforeStorage()
    {
        var persona = new TavernPersona(Guid.NewGuid(), "Name", "", "Bad\ud800", "prompt", 2, "system");
        Assert.Throws<ArgumentException>(() => TavernPersonas.Validate(new([persona], persona.Id, null)));
    }
}
