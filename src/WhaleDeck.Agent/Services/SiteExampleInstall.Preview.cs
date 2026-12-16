using System.Text.Json.Nodes;

namespace WhaleDeck.Agent.Services;

internal sealed partial record SiteExampleInstall
{
    // Compare saved settings, not the live container. Only validated public numbers may enter the plan.
    internal IReadOnlyList<string> Preview(SiteExampleInstall saved, bool editCapacity, bool apply)
    {
        var lines = new List<string>();
        if (HostPort != saved.HostPort)
            lines.Add($"本机端口从 {saved.HostPort} 改为 {HostPort}。");
        if (Cpus != saved.Cpus)
            lines.Add(FormattableString.Invariant($"CPU 上限从 {saved.Cpus:0.##} 核改为 {Cpus:0.##} 核。"));
        if (MemoryMiB != saved.MemoryMiB)
            lines.Add($"内存上限从 {saved.MemoryMiB} MiB 改为 {MemoryMiB} MiB。");
        if (editCapacity) lines.Add("更新每箱件数，具体数值已隐藏。");
        if (lines.Count == 0 && apply)
            lines.Add(FormattableString.Invariant($"使用已保存的配置。本机端口 {HostPort}，CPU 上限 {Cpus:0.##} 核，内存上限 {MemoryMiB} MiB。"));
        return lines;
    }

    internal static bool IsSettingsEdit(JsonObject input) =>
        input.All(pair => pair.Key is "services" or "environment" or "apply") &&
        (!input.ContainsKey("environment") || input["environment"] is JsonObject { Count: 1 } environment &&
            environment["set"] is JsonObject { Count: 1 } values && values.ContainsKey("BOX_CAPACITY")) &&
        (!input.ContainsKey("services") || input["services"] is JsonObject services && services.All(service => service.Key == "app" &&
            service.Value is JsonObject fields && fields.All(field => field.Key is "ports" or "cpus" or "memoryMb")));
}
