using System.Net.Sockets;
using Grpc.Core;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Infrastructure.Catalog;

/// <summary>Local entries remain visible when the remote popular catalog is offline.</summary>
public sealed class BundledCatalogProvider(ICatalogProvider popular, IAgentGateway agent) : ICatalogProvider
{
    public async Task<CatalogResultDto> GetPopularAsync(CancellationToken cancellationToken)
    {
        var remoteTask = popular.GetPopularAsync(cancellationToken);
        var resources = ReadApplicationsAsync(cancellationToken);
        var localTask = Task.WhenAll(BundledApplications.All.Select(
            definition => ReadLocalAsync(definition, resources, cancellationToken)));
        await Task.WhenAll(remoteTask, localTask);
        var remote = await remoteTask;
        var local = await localTask;
        var reserved = local.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return remote with { Applications = [.. local, .. remote.Applications.Where(item => !reserved.Contains(item.Id))] };
    }

    private async Task<IReadOnlyCollection<ManagedResourceDto>> ReadApplicationsAsync(CancellationToken cancellationToken)
    {
        try { return await agent.ListResourcesAsync("applications", cancellationToken); }
        catch (Exception exception) when (exception is RpcException or IOException or SocketException) { return []; }
    }

    private async Task<CatalogApplicationDto> ReadLocalAsync(BundledApplicationDefinition definition,
        Task<IReadOnlyCollection<ManagedResourceDto>> resources, CancellationToken cancellationToken)
    {
        var available = false;
        string? reason;
        try
        {
            var image = await agent.InspectApplicationImageAsync(definition.Image, false, cancellationToken);
            available = image.ImageId == definition.Image && image.OperatingSystem == definition.OperatingSystem &&
                        image.Architecture == definition.Architecture && image.NativePlatform;
            reason = available ? null : "此版本仅支持 Linux amd64。请检查镜像版本和主机架构。";
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.NotFound)
        {
            reason = definition.SiteExample is null ? "本机缺少随包镜像，请完成同版本的完整安装。" : "本机还没有这个版本的示例镜像。";
        }
        catch (Exception exception) when (exception is RpcException or IOException or SocketException)
        {
            reason = "暂时无法核验本机镜像，请检查宿主服务后刷新。";
        }
        var resource = (await resources).FirstOrDefault(item =>
            item.Attributes.GetValueOrDefault("bundledApplicationId") == definition.Id ||
            item.Id == "application:" + definition.Id && definition.SiteExample is null);
        return new(definition.Id, definition.Name, definition.Description, definition.Image, definition.Version,
            null, resource is not null, resource?.State, definition.SiteExample is null ? "bundled" : "site-example",
            definition.TemplateId, definition.Version, available, reason, definition.DefaultPorts, definition.DataTarget,
            definition.SiteExample?.Cpu, definition.SiteExample?.MemoryMiB);
    }
}
