using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed class WorkspaceIdeSettings
{
    public const string Section = "DevelopmentWorkspaceIde";
    public string? PanelOrigin { get; set; }
    public WorkspaceIdeRegistration[] Targets { get; set; } = [];
}

public sealed record WorkspaceIdeRegistration(Guid WorkspaceId, Guid InstanceId, string Origin);

/// <summary>Only operator-registered instances on dedicated hosts can receive workspace traffic.</summary>
public sealed class WorkspaceIdeRoutes
{
    public const string RedeemPath = "/.well-known/whaledeck/workspace-session";
    public const string CookieName = "__Host-whaledeck.ide";
    private readonly Dictionary<Guid, WorkspaceSessionTarget> _workspaces = [];
    private readonly Dictionary<string, WorkspaceSessionTarget> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public WorkspaceIdeRoutes(WorkspaceIdeSettings settings)
    {
        if (settings.Targets.Length == 0) return;
        PanelOrigin = RequireOrigin(settings.PanelOrigin);
        var panelHost = new Uri(PanelOrigin).IdnHost;
        foreach (var registration in settings.Targets)
        {
            var origin = RequireOrigin(registration.Origin);
            var host = new Uri(origin).IdnHost;
            var target = new WorkspaceSessionTarget(registration.WorkspaceId, "ide", "code-server",
                registration.InstanceId, null, origin);
            if (target.WorkspaceId == Guid.Empty || target.InstanceId == Guid.Empty ||
                StringComparer.OrdinalIgnoreCase.Equals(host, panelHost) ||
                !_workspaces.TryAdd(target.WorkspaceId, target) || !_hosts.TryAdd(host, target))
                throw new InvalidOperationException("WORKSPACE_IDE_REGISTRATION_INVALID");
        }
    }

    public string? PanelOrigin { get; }
    public IEnumerable<string> Hosts => PanelOrigin is null ? [] : _hosts.Keys.Append(new Uri(PanelOrigin).IdnHost);
    public WorkspaceSessionTarget? ForWorkspace(Guid id) => _workspaces.GetValueOrDefault(id);
    public WorkspaceSessionTarget? ForHost(string host) => _hosts.GetValueOrDefault(host);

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
