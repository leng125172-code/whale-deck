using WhaleDeck.Api.Controllers;

namespace WhaleDeck.IntegrationTests.Architecture;

public sealed class LayerReferenceTests
{
    [Fact]
    public void ApiAssemblyLoadsSuccessfully()
    {
        var assembly = typeof(ReleaseAuditsController).Assembly;

        Assert.Equal("WhaleDeck.Api", assembly.GetName().Name);
    }
}
