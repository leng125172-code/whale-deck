using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.Agent.Sites;

internal sealed record WebsiteMaintenancePlan(int SchemaVersion, string RegistrationSha256,
    string ResourceRegistrySha256, SiteRuntimeResumePlan Plan, string ConfirmationSha256);

/// <summary>Fixed local maintenance command, entered before creating any Agent listener.</summary>
[SupportedOSPlatform("linux")]
internal static class WebsiteRuntimeMaintenance
{
    private const string Profile = "/etc/whaledeck/site-runtime.json";
    private const string Resources = "/etc/whaledeck/resources.json";
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        MaxDepth = 8
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (!OperatingSystem.IsLinux()) throw new InvalidOperationException("SITE_MAINTENANCE_LINUX_REQUIRED");
            var mode = args.Length >= 2 ? args[1] : "";
            if (mode is not ("plan" or "resume" or "observe" or "complete") ||
                args.Length != (mode is "resume" or "complete" ? 3 : 2))
                throw new InvalidOperationException("SITE_MAINTENANCE_ARGUMENTS_INVALID");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token = timeout.Token;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Agent:RequireResourceRegistry"] = "true" }).Build();
            using var registration = WebsiteRuntimeRegistration.Load(configuration)
                ?? throw new InvalidOperationException("SITE_MAINTENANCE_DISABLED");
            var profileBytes = File.ReadAllBytes(Profile);
            var resourceBytes = File.ReadAllBytes(Resources);
            var profileDigest = Digest(profileBytes); var resourceDigest = Digest(resourceBytes);
            Task Authorize(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!File.ReadAllBytes(Profile).AsSpan().SequenceEqual(profileBytes) ||
                    !File.ReadAllBytes(Resources).AsSpan().SequenceEqual(resourceBytes))
                    throw new InvalidOperationException("WEBSITE_RUNTIME_REGISTRATION_CHANGED");
                return registration.RequireCurrent(cancellation);
            }
            await Authorize(token);
            var manager = new SiteRuntimeProvisioning(new BoundedProcessRunner(), registration.Registry,
                registration.ResourceId, registration.ImageId, registration.RuntimeUser, registration.Content, existingOnly: true);
            if (mode == "plan")
            {
                var plan = await manager.PlanStoppedResumeAsync(registration.OperationId, registration.Allocation,
                    registration.ProtectedListeners, Authorize, token);
                Console.WriteLine(JsonSerializer.Serialize(CreatePlan(profileDigest, resourceDigest, plan), Json));
                return 0;
            }
            using var input = Console.OpenStandardInput();
            var buffer = new byte[8193]; var length = 0;
            while (length < buffer.Length)
            {
                var read = await input.ReadAsync(buffer.AsMemory(length), token);
                if (read == 0) break;
                length += read;
            }
            var confirmed = ReadPlan(buffer.AsSpan(0, length), mode == "observe" ? null : args[2]);
            if (confirmed.RegistrationSha256 != profileDigest || confirmed.ResourceRegistrySha256 != resourceDigest ||
                confirmed.Plan.OperationId != registration.OperationId)
                throw new InvalidOperationException("SITE_MAINTENANCE_REGISTRATION_CHANGED");
            await Authorize(token);
            if (mode == "observe")
            {
                var result = await manager.ObserveResumeAsync(confirmed.Plan, registration.Allocation, Authorize, token);
                Console.WriteLine(JsonSerializer.Serialize(result, Json));
            }
            else
            {
                var result = mode == "resume"
                    ? await manager.ResumeStoppedAsync(confirmed.Plan, registration.Allocation, registration.ProtectedListeners, Authorize, token)
                    : await manager.ConfirmResumeAsync(confirmed.Plan, registration.Allocation, Authorize, token);
                Console.WriteLine(JsonSerializer.Serialize(result, Json));
            }
            return 0;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or
            UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            var code = error is OperationCanceledException ? "SITE_MAINTENANCE_TIMEOUT" :
                error.Message.Length is > 0 and <= 100 && error.Message.All(value => char.IsAsciiLetterUpper(value) || value == '_')
                    ? error.Message : "SITE_MAINTENANCE_REJECTED";
            Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = false, Code = code }, Json));
            return 1;
        }
    }

    internal static WebsiteMaintenancePlan CreatePlan(string profile, string resources, SiteRuntimeResumePlan plan)
    {
        var result = new WebsiteMaintenancePlan(1, profile, resources, plan, "");
        return result with { ConfirmationSha256 = Confirmation(result) };
    }

    internal static WebsiteMaintenancePlan ReadPlan(ReadOnlySpan<byte> bytes, string? confirmation)
    {
        if (bytes.Length is < 1 or > 8192) throw Invalid();
        using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        RequireUnique(document.RootElement);
        var result = document.RootElement.Deserialize<WebsiteMaintenancePlan>(Json) ?? throw Invalid();
        if (result.SchemaVersion != 1 || result.Plan is null || result.Plan.OperationId == Guid.Empty) throw Invalid();
        foreach (var value in new[] { result.RegistrationSha256, result.ResourceRegistrySha256, result.ConfirmationSha256,
            result.Plan.ContainerId, result.Plan.NetworkId, result.Plan.TopologySha256, result.Plan.PlanSha256 })
            SitePublicationFiles.RequireGeneration(value);
        if (Confirmation(result) != result.ConfirmationSha256 || confirmation is not null && confirmation != result.ConfirmationSha256)
            throw new InvalidOperationException("SITE_MAINTENANCE_CONFIRMATION_CHANGED");
        return result;
    }

    private static void RequireUnique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!fields.Add(property.Name)) throw Invalid();
                RequireUnique(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RequireUnique(item);
    }

    private static string Confirmation(WebsiteMaintenancePlan value) => Digest(Encoding.UTF8.GetBytes(
        "whaledeck-site-maintenance-v1\n" + JsonSerializer.Serialize(new
        { value.SchemaVersion, value.RegistrationSha256, value.ResourceRegistrySha256, value.Plan }, Json)));
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static InvalidOperationException Invalid() => new("SITE_MAINTENANCE_PLAN_INVALID");
}
