using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Controllers;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class HostProcessRouteTests
{
    [Fact]
    public void DirectoryUsageIsAdministratorOnlyWithoutPathParametersOrCaching()
    {
        var controller = typeof(HostController);
        Assert.Contains(controller.GetCustomAttributes<AuthorizeAttribute>(), item => item.Policy == "Administrator");
        var scan = controller.GetMethod(nameof(HostController.StorageDirectories))!;
        Assert.Null(scan.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("storage-directories", scan.GetCustomAttribute<HttpGetAttribute>()?.Template);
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
