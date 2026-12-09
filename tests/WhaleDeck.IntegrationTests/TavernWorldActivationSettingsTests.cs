using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldActivationSettingsTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Depth\":0,\"IncludeNames\":false}")]
    [InlineData("{\"Depth\":3,\"InsertionStrategy\":\"global-first\"}")]
    public void ExistingStoredJsonAddsPinnedDefaultsWithoutReplacingOriginalFields(string json)
    {
        var value = JsonSerializer.Deserialize<TavernWorldScanDraft>(json)!;
        TavernWorldScanSettingsService.Validate(value);
        Assert.False(value.Recursive); Assert.Equal(0, value.MaximumSteps); Assert.Equal(0, value.MinimumActivations);
        Assert.Equal(0, value.MinimumDepthMaximum); Assert.Equal(25, value.BudgetPercent); Assert.Equal(0, value.BudgetCap);
        Assert.False(value.UseGroupScoring); Assert.False(value.NotifyOnOverflow);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("Depth", out var depth)) Assert.Equal(depth.GetInt32(), value.Depth);
        if (document.RootElement.TryGetProperty("IncludeNames", out var names)) Assert.Equal(names.GetBoolean(), value.IncludeNames);
        if (document.RootElement.TryGetProperty("InsertionStrategy", out var strategy)) Assert.Equal(strategy.GetString(), value.InsertionStrategy);
    }

    [Fact]
    public void InvalidActivationSettingsRejectBeforeTheyCanBecomeRuntimeOptions()
    {
        TavernWorldScanDraft[] values = [new(MaximumSteps: -1), new(MaximumSteps: 1001), new(MinimumActivations: -1),
            new(MinimumActivations: 8193), new(MinimumDepthMaximum: -1), new(MinimumDepthMaximum: 1001),
            new(MaximumSteps: 1, MinimumActivations: 1), new(BudgetPercent: double.NaN), new(BudgetPercent: double.PositiveInfinity),
            new(BudgetPercent: -0.01), new(BudgetPercent: 100.01), new(BudgetCap: -1), new(BudgetCap: 1000001)];
        foreach (var value in values)
            Assert.Equal("TAVERN_WORLD_SCAN_INVALID", Assert.Throws<ArgumentException>(() => TavernWorldScanSettingsService.Validate(value)).Message);
        Assert.Equal("TAVERN_WORLD_SCAN_INVALID", Assert.Throws<ArgumentException>(() => TavernWorldScanSettingsService.Validate(null)).Message);
        TavernWorldScanSettingsService.Validate(new(MaximumSteps: 1000, BudgetPercent: 0, BudgetCap: 1000000));
        TavernWorldScanSettingsService.Validate(new(MinimumActivations: 8192, MinimumDepthMaximum: 1000, BudgetPercent: 100));
    }
}
