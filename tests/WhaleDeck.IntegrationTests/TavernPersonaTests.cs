using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernPersonaTests
{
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
