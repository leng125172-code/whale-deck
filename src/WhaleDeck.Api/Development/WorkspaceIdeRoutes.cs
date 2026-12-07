using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed class WorkspaceIdeSettings
{
    public const string Section = "DevelopmentWorkspaceIde";
    public string? PanelOrigin { get; set; }
    public WorkspaceIdeRegistration[] Targets { get; set; } = [];
    public ManagedWorkspaceIdeRoute[] ManagedTargets { get; set; } = [];
}

public sealed record WorkspaceIdeRegistration(Guid WorkspaceId, Guid InstanceId, string Origin);
public sealed record ManagedWorkspaceIdeRoute(Guid WorkspaceId, string Origin);

/// <summary>Only operator-registered instances on dedicated hosts can receive workspace traffic.</summary>
public sealed class WorkspaceIdeRoutes
{
    public const string RedeemPath = "/.well-known/whaledeck/workspace-session";
    public const string CookieName = "__Host-whaledeck.ide";
    private readonly Dictionary<Guid, WorkspaceSessionTarget> _workspaces = [];
    private readonly Dictionary<string, WorkspaceSessionTarget> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public WorkspaceIdeRoutes(WorkspaceIdeSettings settings)
    {
        if (settings.Targets.Length == 0 && settings.ManagedTargets.Length == 0) return;
        PanelOrigin = RequireOrigin(settings.PanelOrigin);
        var panelHost = new Uri(PanelOrigin).IdnHost;
        foreach (var registration in settings.Targets)
        {
            if (registration.InstanceId == Guid.Empty)
                throw new InvalidOperationException("WORKSPACE_IDE_REGISTRATION_INVALID");
            AddRoute(registration.WorkspaceId, registration.Origin, registration.InstanceId);
        }
        foreach (var managed in settings.ManagedTargets)
            AddRoute(managed.WorkspaceId, managed.Origin, Guid.Empty);

        void AddRoute(Guid workspaceId, string configuredOrigin, Guid instanceId)
        {
            var origin = RequireOrigin(configuredOrigin);
            var host = new Uri(origin).IdnHost;
            var target = new WorkspaceSessionTarget(workspaceId, "ide", "code-server", instanceId, null, origin);
            if (target.WorkspaceId == Guid.Empty ||
                StringComparer.OrdinalIgnoreCase.Equals(host, panelHost) ||
                !_workspaces.TryAdd(target.WorkspaceId, target) || !_hosts.TryAdd(host, target))
                throw new InvalidOperationException("WORKSPACE_IDE_REGISTRATION_INVALID");
        }
    }

    public string? PanelOrigin { get; }
    public IEnumerable<string> Hosts => PanelOrigin is null ? [] : _hosts.Keys.Append(new Uri(PanelOrigin).IdnHost);
    public WorkspaceSessionTarget? ForWorkspace(Guid id) => Resolve(_workspaces.GetValueOrDefault(id));
    public WorkspaceSessionTarget? ForHost(string host) => Resolve(_hosts.GetValueOrDefault(host));
    public bool IsWorkspaceHost(string host) => _hosts.ContainsKey(host);
    public bool IsCurrent(WorkspaceSessionTarget target) => ForWorkspace(target.WorkspaceId) == target;

    private static WorkspaceSessionTarget? Resolve(WorkspaceSessionTarget? target)
    {
        if (target is null || target.InstanceId != Guid.Empty) return target;
        return WorkspaceIdeSocket.ActiveInstance(target.WorkspaceId) is { } instanceId
            ? target with { InstanceId = instanceId } : null;
    }

    public static bool IsOrigin(HttpRequest request, string origin)
    {
        if (!request.IsHttps || !request.Host.HasValue) return false;
        var header = request.Host.Value;
        return Uri.TryCreate("https://" + header, UriKind.Absolute, out var address) &&
            address.GetLeftPart(UriPartial.Authority) == origin &&
            string.Equals(header, address.Authority, StringComparison.OrdinalIgnoreCase);
    }

    private static string RequireOrigin(string? value)
    {
        if (value is not { Length: > 0 and <= 254 } || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 ||
            value != uri.GetLeftPart(UriPartial.Authority) || uri.HostNameType == UriHostNameType.Unknown ||
            uri.Host.EndsWith('.') || Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown)
            throw new InvalidOperationException("WORKSPACE_IDE_ORIGIN_INVALID");
        return value;
    }
}
