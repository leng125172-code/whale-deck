using System.Net.Sockets;
using Grpc.Core;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Infrastructure.Catalog;

/// <summary>Local bundle entries remain visible when the remote popular catalog is offline.</summary>
public sealed class BundledCatalogProvider(ICatalogProvider popular, IAgentGateway agent) : ICatalogProvider
{
    public async Task<CatalogResultDto> GetPopularAsync(CancellationToken cancellationToken)
    {
        var remoteTask = popular.GetPopularAsync(cancellationToken);
        var localTask = ReadPurchaseAsync(cancellationToken);
        await Task.WhenAll(remoteTask, localTask);
        var remote = await remoteTask;
        var local = await localTask;
        return remote with { Applications = new[] { local }.Concat(remote.Applications.Where(
            item => !string.Equals(item.Id, local.Id, StringComparison.OrdinalIgnoreCase))).ToArray() };
    }

    private async Task<CatalogApplicationDto> ReadPurchaseAsync(CancellationToken cancellationToken)
    {
        var definition = BundledApplications.Purchase;
        var available = false;
        var installed = false;
        string? state = null;
        string? reason;
        try
        {
            var image = await agent.InspectApplicationImageAsync(definition.Image, false, cancellationToken);
            available = image.ImageId == definition.Image && image.OperatingSystem == definition.OperatingSystem &&
                        image.Architecture == definition.Architecture && image.NativePlatform;
            reason = available ? null : "此随包版本仅支持 Linux amd64，当前镜像或主机平台不匹配。";
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.NotFound)
        {
            reason = "本机缺少随包镜像，请完成同版本的完整安装。";
        }
        catch (Exception exception) when (exception is RpcException or IOException or SocketException)
        {
            reason = "暂时无法核验本机镜像，请检查宿主服务后刷新。";
        }
        try
        {
            var resources = await agent.ListResourcesAsync("applications", cancellationToken);
            var resource = resources.FirstOrDefault(item => item.Id == "application:" + definition.Id ||
                item.Attributes.GetValueOrDefault("bundledApplicationId") == definition.Id);
            installed = resource is not null;
            state = resource?.State;
        }
        catch (Exception exception) when (exception is RpcException or IOException or SocketException) { }
        return new(definition.Id, definition.Name, definition.Description, definition.Image, definition.Version,
            null, installed, state, "bundled", definition.TemplateId, definition.Version, available, reason,
            definition.DefaultPorts, definition.DataTarget);
    }
}
