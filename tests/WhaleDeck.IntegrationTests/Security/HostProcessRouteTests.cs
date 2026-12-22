using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Controllers;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class HostProcessRouteTests
{
    [Theory]
    [InlineData(nameof(HostController.StorageDirectories), "storage-directories")]
    [InlineData(nameof(HostController.DockerUsage), "docker-usage")]
    public void UsageIsAdministratorOnlyWithoutPathParametersOrCaching(string method, string route)
    {
        var controller = typeof(HostController);
        Assert.Contains(controller.GetCustomAttributes<AuthorizeAttribute>(), item => item.Policy == "Administrator");
        var scan = controller.GetMethod(method)!;
        Assert.Null(scan.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal(route, scan.GetCustomAttribute<HttpGetAttribute>()?.Template);
        Assert.True(scan.GetCustomAttribute<ResponseCacheAttribute>()?.NoStore);
        Assert.Equal(typeof(CancellationToken), Assert.Single(scan.GetParameters()).ParameterType);
    }

    [Fact]
    public void ProcessesAreAdministratorReadOnlyRoutes()
    {
        Assert.Contains(typeof(HostController).GetCustomAttributes<AuthorizeAttribute>(), item => item.Policy == "Administrator");
        var routes = typeof(HostController).GetMethods().SelectMany(method => method.GetCustomAttributes<HttpGetAttribute>()).Select(item => item.Template);
        Assert.Contains("processes", routes);
        Assert.Contains("processes/{pid:int}", routes);
        Assert.Empty(typeof(HostController).GetMethods().SelectMany(method => method.GetCustomAttributes<HttpPostAttribute>()));
    }
}
