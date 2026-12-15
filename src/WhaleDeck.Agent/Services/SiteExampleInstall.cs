using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal sealed partial record SiteExampleInstall(int HostPort, decimal Cpus, int MemoryMiB)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static SiteExampleInstall Parse(BundledApplicationDefinition definition, IReadOnlyDictionary<string, string> parameters)
    {
        var settings = definition.SiteExample ?? throw Invalid();
        var port = parameters.GetValueOrDefault("ports", definition.DefaultPorts);
        var match = Mapping().Match(port);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, Invariant, out var host) ||
            !AllowedPort(host) ||
            !decimal.TryParse(parameters.GetValueOrDefault("cpus", settings.Cpu.ToString(Invariant)),
                NumberStyles.AllowDecimalPoint, Invariant, out var cpu) ||
            !int.TryParse(parameters.GetValueOrDefault("memoryMb", settings.MemoryMiB.ToString(Invariant)),
                NumberStyles.None, Invariant, out var memory) || !AllowedBudget(cpu, memory))
            throw Invalid();
        ValidateEnvironment(parameters.GetValueOrDefault("environment", ""));
        return new(host, cpu, memory);
    }

    internal void CheckPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try { socket.Bind(new IPEndPoint(IPAddress.Loopback, HostPort)); }
        catch (SocketException) { throw new InvalidOperationException($"本机端口 {HostPort} 不可用，请换一个端口。"); }
    }

    internal static void ValidateEnvironment(string contents)
    {
        if (contents.Length != 0 && !Capacity().IsMatch(contents))
            throw new InvalidOperationException("装箱示例只接受 BOX_CAPACITY，取值为 1 到 999999 的整数。");
    }

    internal static void ValidateModel(JsonObject model, string slug, BundledApplicationDefinition definition)
    {
        var defaults = definition.SiteExample ?? throw Invalid();
        var project = "whaledeck-app-" + slug;
        if (model["name"]?.ToString() != project || model["services"] is not JsonObject { Count: 1 } services ||
            services["app"] is not JsonObject app || app["image"]?.ToString() != definition.Image ||
            app["container_name"]?.ToString() != project || app["user"]?.ToString() != "1000:1000" ||
            app["read_only"]?.GetValue<bool>() != true || app["pull_policy"]?.ToString() != "never" ||
            app["cap_drop"] is not JsonArray { Count: 1 } drop || drop[0]?.ToString() != "ALL" ||
            app["security_opt"] is not JsonArray { Count: 1 } options || options[0]?.ToString() != "no-new-privileges:true" ||
            app["pids_limit"]?.ToString() != defaults.Pids.ToString(Invariant) ||
            app.Any(pair => pair.Value is not null && pair.Key is "entrypoint" or "command" or "build" or "healthcheck" or "privileged" or
                "cap_add" or "network_mode" or "devices" or "deploy" or "secrets" or "configs" or "volumes") ||
            app["ports"] is not JsonArray { Count: 1 } ports || ports[0] is not JsonObject port ||
            port["target"]?.ToString() != defaults.Port.ToString(Invariant) || port["host_ip"]?.ToString() != "127.0.0.1" ||
            port["protocol"]?.ToString() != "tcp" ||
            !int.TryParse(port["published"]?.ToString(), NumberStyles.None, Invariant, out var host) || !AllowedPort(host) ||
            !decimal.TryParse(app["cpus"]?.ToString(), NumberStyles.AllowDecimalPoint, Invariant, out var cpus) ||
            !AllowedBudget(cpus, MemoryMiBFromCompose(app["mem_limit"]?.ToString())))
            throw Invalid();
        if (app["environment"] is { } environment)
        {
            if (environment is not JsonObject values || values.Any(pair => pair.Key != "BOX_CAPACITY")) throw Invalid();
            if (values.ContainsKey("BOX_CAPACITY")) ValidateEnvironment("BOX_CAPACITY=" + values["BOX_CAPACITY"]);
        }
    }

    // Compose preserves the suffix before interpolation and reports bytes in the resolved model.
    private static int MemoryMiBFromCompose(string? text)
    {
        if (string.IsNullOrEmpty(text)) throw Invalid();
        var inMiB = text.EndsWith('m');
        if (!long.TryParse(inMiB ? text[..^1] : text, NumberStyles.None, Invariant, out var value)) throw Invalid();
        if (!inMiB && value % 1048576 != 0) throw Invalid();
        var result = inMiB ? value : value / 1048576;
        return result <= int.MaxValue ? (int)result : throw Invalid();
    }

    private static bool AllowedPort(int value) => value is >= 1024 and <= 65535 and not (8080 or 8081 or 18080 or 18081);
    private static bool AllowedBudget(decimal cpu, int memory) =>
        cpu is >= 0.25m and <= 4m && cpu % 0.25m == 0 && memory is >= 128 and <= 4096;
    private static InvalidOperationException Invalid() => new("请核对示例的镜像、启动配置、本机端口和资源限制。");

    [GeneratedRegex(@"\A127\.0\.0\.1:([1-9][0-9]{3,4}):8080(?:/tcp)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Mapping();

    [GeneratedRegex("""\ABOX_CAPACITY=(?:[1-9][0-9]{0,5}|"[1-9][0-9]{0,5}")(?:\r?\n)?\z""", RegexOptions.CultureInvariant)]
    private static partial Regex Capacity();
}
