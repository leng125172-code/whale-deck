using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed class WorkspaceIdeSettings
{
    public const string Section = "DevelopmentWorkspaceIde";
    public string? PanelOrigin { get; set; }
    public WorkspaceIdeRegistration[] Targets { get; set; } = [];
    public ManagedWorkspaceIdeRoute[] ManagedTargets { get; set; } = [];
    public WorkspacePreviewRoute[] PreviewTargets { get; set; } = [];
}

public sealed record WorkspaceIdeRegistration(Guid WorkspaceId, Guid InstanceId, string Origin);
public sealed record ManagedWorkspaceIdeRoute(Guid WorkspaceId, string Origin);
public sealed record WorkspacePreviewRoute(Guid WorkspaceId, string Service, int Slot, string Origin);
public sealed record WorkspacePreviewStatus(string Service, string Origin, int Slot, bool Ready);

/// <summary>Only operator-registered instances on dedicated hosts can receive workspace traffic.</summary>
public sealed class WorkspaceIdeRoutes
{
    public const string RedeemPath = "/.well-known/whaledeck/workspace-session";
    public const string CookieName = "__Host-whaledeck.ide";
    internal const string LocalIdeName = WorkspaceSessions.DesktopTargetName;
    private const string PreviewCookieName = "__Host-whaledeck.preview";
    private readonly Dictionary<Guid, WorkspaceSessionTarget> _workspaces = [];
    private readonly Dictionary<string, Route> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Guid Workspace, string Service), Route> _previews = [];

    private sealed record Route(WorkspaceSessionTarget Target, int PreviewSlot = 0);

    public WorkspaceIdeRoutes(WorkspaceIdeSettings settings)
    {
        if (settings.Targets.Length == 0 && settings.ManagedTargets.Length == 0 && settings.PreviewTargets.Length == 0) return;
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
        var slots = new HashSet<(Guid, int)>();
        foreach (var preview in settings.PreviewTargets)
        {
            if (preview.WorkspaceId == Guid.Empty || preview.Slot is < 1 or > 8 ||
                preview.Service is not { Length: > 0 and <= 64 } ||
                preview.Service.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')) ||
                !_workspaces.TryGetValue(preview.WorkspaceId, out var ide) || ide.InstanceId != Guid.Empty ||
                !slots.Add((preview.WorkspaceId, preview.Slot)))
                throw new InvalidOperationException("WORKSPACE_PREVIEW_REGISTRATION_INVALID");

            var origin = RequireOrigin(preview.Origin);
            var route = new Route(new(preview.WorkspaceId, "preview", preview.Service, Guid.Empty, null, origin), preview.Slot);
            if (!_previews.TryAdd((preview.WorkspaceId, preview.Service), route))
                throw new InvalidOperationException("WORKSPACE_PREVIEW_REGISTRATION_INVALID");
            AddHost(route);
        }

        void AddRoute(Guid workspaceId, string configuredOrigin, Guid instanceId)
        {
            var origin = RequireOrigin(configuredOrigin);
            var target = new WorkspaceSessionTarget(workspaceId, "ide", "code-server", instanceId, null, origin);
            if (target.WorkspaceId == Guid.Empty || !_workspaces.TryAdd(target.WorkspaceId, target))
                throw new InvalidOperationException("WORKSPACE_IDE_REGISTRATION_INVALID");
            AddHost(new(target));
        }

        void AddHost(Route route)
        {
            var host = new Uri(route.Target.Origin).IdnHost;
            if (StringComparer.OrdinalIgnoreCase.Equals(host, panelHost) || !_hosts.TryAdd(host, route))
                throw new InvalidOperationException("WORKSPACE_IDE_REGISTRATION_INVALID");
        }
    }

    public string? PanelOrigin { get; }
    public IEnumerable<string> Hosts => PanelOrigin is null ? [] : _hosts.Keys.Append(new Uri(PanelOrigin).IdnHost);
    public WorkspaceSessionTarget? ForWorkspace(Guid id) => ResolveIde(_workspaces.GetValueOrDefault(id));
    public WorkspaceSessionTarget? ForHost(string host) => _hosts.TryGetValue(host, out var route) ? Resolve(route) : null;
    public WorkspaceSessionTarget? ForPreview(Guid id, string service) =>
        _previews.TryGetValue((id, service), out var route) ? Resolve(route) : null;
    public WorkspacePreviewStatus[] Previews(Guid id, bool active) => _previews.Values
        .Where(route => route.Target.WorkspaceId == id).OrderBy(route => route.PreviewSlot)
        .Select(route => new WorkspacePreviewStatus(route.Target.Name, route.Target.Origin, route.PreviewSlot,
            active && Resolve(route) is not null)).ToArray();
    public bool IsWorkspaceHost(string host) => _hosts.ContainsKey(host);
    public WorkspaceSessionTarget? ForLocalIde(Guid id)
    {
        var ide = _workspaces.GetValueOrDefault(id);
        if (ide is null || ide.InstanceId != Guid.Empty || WorkspaceIdeSocket.ActiveInstance(id) is not { } run ||
            WorkspaceIdeSocket.ActivePreview(id, run, 0) is not { } bridge)
            return null;
        return ide with { Name = LocalIdeName, InstanceId = bridge, RunId = run };
    }

    public bool IsCurrent(WorkspaceSessionTarget target) => (target.Kind switch
    {
        "preview" => ForPreview(target.WorkspaceId, target.Name),
        "ide" when target.Name == LocalIdeName => ForLocalIde(target.WorkspaceId),
        _ => ForWorkspace(target.WorkspaceId)
    }) == target;
    public static string CookieFor(WorkspaceSessionTarget target) => target.Kind == "preview" ? PreviewCookieName : CookieName;

    private static WorkspaceSessionTarget? Resolve(Route route)
    {
        var target = route.Target;
        if (route.PreviewSlot == 0) return ResolveIde(target);
        if (WorkspaceIdeSocket.ActiveInstance(target.WorkspaceId) is not { } run ||
            WorkspaceIdeSocket.ActivePreview(target.WorkspaceId, run, route.PreviewSlot) is not { } instance)
            return null;
        return target with { RunId = run, InstanceId = instance };
    }

    private static WorkspaceSessionTarget? ResolveIde(WorkspaceSessionTarget? target)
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
