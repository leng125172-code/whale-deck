using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.UnitTests.Agent;

public sealed class BundledApplicationLifecycleTests
{
    private const string Slug = "purchase-team";
    private static JsonObject Manifest() => new()
    {
        ["slug"] = Slug, ["image"] = BundledApplications.Purchase.Image, ["autoUpdate"] = false,
        ["bundledApplicationId"] = BundledApplications.Purchase.Id,
        ["templateId"] = BundledApplications.Purchase.TemplateId, ["templateVersion"] = BundledApplications.Purchase.Version
    };

    private static JsonObject Model() => new()
    {
        ["name"] = "whaledeck-app-" + Slug,
        ["services"] = new JsonObject { ["app"] = new JsonObject
        {
            ["image"] = BundledApplications.Purchase.Image, ["user"] = "1000:1000", ["read_only"] = true,
            ["volumes"] = new JsonArray(new JsonObject
            { ["type"] = "volume", ["source"] = "data", ["target"] = BundledApplications.Purchase.DataTarget, ["read_only"] = false })
        } },
        ["volumes"] = new JsonObject { ["data"] = new JsonObject { ["name"] = BundledApplicationInstall.VolumeName(Slug) } }
    };

    [Theory]
    [InlineData("""{"image":"alpine:latest"}""")]
    [InlineData("""{"templateId":"bundled-unknown"}""")]
    [InlineData("""{"templateVersion":"2"}""")]
    [InlineData("""{"slug":"other"}""")]
    [InlineData("""{"bundledApplicationId":"other"}""")]
    [InlineData("""{"autoUpdate":true}""")]
    [InlineData("""{"autoUpdate":null}""")]
    [InlineData("""{"templateId":null}""")]
    [InlineData("""{"templateId":null,"bundledApplicationId":17}""")]
    public void AlteredInstalledIdentityCannotFallThroughToRegistryUpdate(string patch)
    {
        var manifest = Manifest();
        foreach (var item in JsonNode.Parse(patch)!.AsObject()) manifest[item.Key] = item.Value?.DeepClone();
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.InstalledDefinition(JsonSerializer.SerializeToElement(manifest), Slug));
    }

    [Fact]
    public void NativeAndGenericInstalledIdentitiesRemainDistinct()
    {
        Assert.Equal(BundledApplications.Purchase,
            BundledApplicationInstall.InstalledDefinition(JsonSerializer.SerializeToElement(Manifest()), Slug));
        Assert.Null(BundledApplicationInstall.InstalledDefinition(JsonSerializer.SerializeToElement(new { slug = Slug, templateId = "managed-compose" }), Slug));
        BundledApplicationInstall.ValidateManualLifecycle(new Dictionary<string, string>());
        BundledApplicationInstall.ValidateManualLifecycle(new Dictionary<string, string> { ["automatic"] = "false" });
    }

    [Theory]
    [InlineData("true")]
    [InlineData("invalid")]
    public void AutomaticOrMalformedReapplyIsRefused(string value) =>
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.ValidateManualLifecycle(new Dictionary<string, string> { ["automatic"] = value }));

    [Theory]
    [InlineData("image")]
    [InlineData("project")]
    [InlineData("extra-service")]
    [InlineData("build")]
    [InlineData("root-user")]
    [InlineData("writable-root")]
    [InlineData("missing-volume")]
    [InlineData("foreign-volume")]
    [InlineData("external-driver")]
    [InlineData("driver-options")]
    [InlineData("bind-data")]
    [InlineData("missing-data")]
    [InlineData("duplicate-data")]
    [InlineData("readonly-data")]
    public void ChangedImageOrLostRetainedDataIsRefusedBeforeRecreation(string change)
    {
        var model = Model(); var app = model["services"]!["app"]!.AsObject();
        var volume = model["volumes"]!["data"]!.AsObject(); var mounts = app["volumes"]!.AsArray();
        switch (change)
        {
            case "image": app["image"] = "alpine:latest"; break;
            case "project": model["name"] = "other"; break;
            case "extra-service": model["services"]!["other"] = new JsonObject(); break;
            case "build": app["build"] = new JsonObject(); break;
            case "root-user": app["user"] = "0:0"; break;
            case "writable-root": app["read_only"] = false; break;
            case "missing-volume": model.Remove("volumes"); break;
            case "foreign-volume": volume["name"] = "other-data"; break;
            case "external-driver": volume["driver"] = "nfs"; break;
            case "driver-options": volume["driver_opts"] = new JsonObject { ["device"] = "/" }; break;
            case "bind-data": mounts[0]!["type"] = "bind"; break;
            case "missing-data": mounts.Clear(); break;
            case "duplicate-data": mounts.Add(mounts[0]!.DeepClone()); break;
            case "readonly-data": mounts[0]!["read_only"] = true; break;
        }
        Assert.Throws<InvalidOperationException>(() => BundledApplicationInstall.ValidateInstalledModel(model, Slug, BundledApplications.Purchase));
    }

    [Fact]
    public void ExistingVolumeAliasAndEditedRuntimeParametersRemainSupportedWithoutMutation()
    {
        var model = Model(); var app = model["services"]!["app"]!;
        var alias = BundledApplicationInstall.VolumeName(Slug);
        model["volumes"] = new JsonObject { [alias] = new JsonObject { ["name"] = alias, ["external"] = true } };
        app["volumes"]![0]!["source"] = alias;
        app["command"] = new JsonArray("custom", "argument"); app["cpus"] = 0.5;
        var before = model.ToJsonString();
        BundledApplicationInstall.ValidateInstalledModel(model, Slug, BundledApplications.Purchase);
        Assert.Equal(before, model.ToJsonString());
    }

    [Theory]
    [InlineData("""{"autoUpdate":true}""")]
    [InlineData("""{"services":{"app":{"image":"alpine:latest"}}}""")]
    [InlineData("""{"services":{"app":{"volumes":[]}}}""")]
    public void StructuredEditCannotSilentlyDetachDataOrEnableAutomaticImageChanges(string input)
    {
        var model = Model(); var manifest = Manifest(); var before = model.ToJsonString();
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Agent:ResourceRegistryFile"] = "missing-bundled-test-registry.json" }).Build());
        Assert.Throws<InvalidOperationException>(() => ApplicationConfigurationPatch.Build(model, "", manifest,
            JsonNode.Parse(input)!.AsObject(), Path.Combine(Path.GetTempPath(), Slug), registry, new HashSet<string>()));
        Assert.Equal(before, model.ToJsonString()); Assert.False(manifest["autoUpdate"]!.GetValue<bool>());
    }

    [Fact]
    public void StructuredRuntimeEditStillPreservesTheBundledIdentityAndData()
    {
        var model = Model(); var manifest = Manifest(); var before = model.ToJsonString();
        manifest["displayName"] = "采购团队";
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Agent:ResourceRegistryFile"] = "missing-bundled-test-registry.json" }).Build());
        var result = ApplicationConfigurationPatch.Build(model, "", manifest, JsonNode.Parse("""
            {"services":{"app":{"cpus":0.5,"command":["custom","argument"]}},"apply":true}
            """)!.AsObject(), Path.Combine(Path.GetTempPath(), Slug), registry, new HashSet<string>());
        Assert.Equal(before, model.ToJsonString()); Assert.True(result.ApplyImmediately);
        Assert.Equal(0.5, result.Model["services"]!["app"]!["cpus"]!.GetValue<double>());
        Assert.Equal(BundledApplications.Purchase.Image, result.Model["services"]!["app"]!["image"]!.ToString());
        Assert.False(result.Manifest["autoUpdate"]!.GetValue<bool>());
        Assert.Equal("采购团队", result.Manifest["displayName"]!.GetValue<string>());
        BundledApplicationInstall.ValidateInstalledModel(result.Model, Slug, BundledApplications.Purchase);
    }
}
