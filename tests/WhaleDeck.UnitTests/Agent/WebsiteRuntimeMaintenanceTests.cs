using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using WhaleDeck.Agent.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class WebsiteRuntimeMaintenanceTests
{
    [Fact]
    public void ConfirmationBindsTheWholeRootRegistrationAndOriginalPlan()
    {
        var value = Plan();
        Assert.Equal(value, WebsiteRuntimeMaintenance.ReadPlan(Encode(value), value.ConfirmationSha256));
        Assert.Equal(value, WebsiteRuntimeMaintenance.ReadPlan(Encode(value), null));
        var error = Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encode(value), new('f', 64)));
        Assert.Equal("SITE_MAINTENANCE_CONFIRMATION_CHANGED", error.Message);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("registry")]
    [InlineData("container")]
    [InlineData("network")]
    [InlineData("topology")]
    [InlineData("plan")]
    [InlineData("operation")]
    public void EditingAnyBoundInputInvalidatesTheConfirmation(string field)
    {
        var value = Plan();
        var changed = field switch
        {
            "profile" => value with { RegistrationSha256 = new('f', 64) },
            "registry" => value with { ResourceRegistrySha256 = new('f', 64) },
            "container" => value with { Plan = value.Plan with { ContainerId = new('f', 64) } },
            "network" => value with { Plan = value.Plan with { NetworkId = new('f', 64) } },
            "topology" => value with { Plan = value.Plan with { TopologySha256 = new('f', 64) } },
            "plan" => value with { Plan = value.Plan with { PlanSha256 = new('f', 64) } },
            _ => value with { Plan = value.Plan with { OperationId = Guid.Parse("22222222-2222-4222-8222-222222222222") } }
        };
        Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encode(changed), changed.ConfirmationSha256));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void UnknownEnvelopeVersionsAreRejected(int version)
    {
        var value = Plan() with { SchemaVersion = version };
        Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encode(value), null));
    }

    [Fact]
    public void DuplicateFieldsAreRejectedAtBothEnvelopeAndNestedPlan()
    {
        var text = JsonSerializer.Serialize(Plan());
        foreach (var changed in new[] { text.Replace("\"SchemaVersion\":1", "\"SchemaVersion\":1,\"SchemaVersion\":1", StringComparison.Ordinal),
            text.Replace("\"Plan\":{", "\"Plan\":{\"ContainerId\":\"" + new string('a', 64) + "\",", StringComparison.Ordinal) })
            Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encoding.UTF8.GetBytes(changed), null));
    }

    [Fact]
    public void ExtraFieldsAndExplicitNullCannotBeIgnored()
    {
        var text = JsonSerializer.Serialize(Plan());
        Assert.Throws<JsonException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encoding.UTF8.GetBytes("{\"Unexpected\":true," + text[1..]), null));
        Assert.Throws<JsonException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encoding.UTF8.GetBytes(text.Replace("\"Plan\":{", "\"Plan\":{\"Unexpected\":true,", StringComparison.Ordinal)), null));
        Assert.Throws<JsonException>(() => WebsiteRuntimeMaintenance.ReadPlan(Encoding.UTF8.GetBytes(text.Replace("\"RegistrationSha256\":\"" + new string('a', 64) + "\"", "\"RegistrationSha256\":null", StringComparison.Ordinal)), null));
    }

    [Fact]
    public void EmptyAndOversizedInputIsRejectedBeforeDeserialization()
    {
        Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan([], null));
        Assert.Throws<InvalidOperationException>(() => WebsiteRuntimeMaintenance.ReadPlan(new byte[8193], null));
    }

    private static WebsiteMaintenancePlan Plan() => WebsiteRuntimeMaintenance.CreatePlan(new('a', 64), new('b', 64),
        new(Guid.Parse("11111111-1111-4111-8111-111111111111"), new('c', 64), new('d', 64), new('e', 64), new('a', 64)));
    private static byte[] Encode(WebsiteMaintenancePlan value) => JsonSerializer.SerializeToUtf8Bytes(value);
}
