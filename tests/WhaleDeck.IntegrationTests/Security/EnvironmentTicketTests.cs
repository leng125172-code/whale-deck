using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StackExchange.Redis;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Secrets;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class EnvironmentTicketTests
{
    private const string Owner = "environment-test";

    private static SecretsController Controller(IOneTimeSecretStore store) => new(store)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Owner)], "test"))
            }
        }
    };

    [Theory]
    [InlineData("BOX_CAPACITY=1")]
    [InlineData("BOX_CAPACITY=25")]
    [InlineData("BOX_CAPACITY=999999")]
    [InlineData("X=")]
    [InlineData("A=B=C\r\nPORT=8090")]
    public async Task ShortAssignmentsReachOnlyTheIntendedOperation(string assignment) =>
        await CheckAsync(new MemoryOneTimeSecretStore(), assignment);

    private static async Task CheckAsync(IOneTimeSecretStore store, string assignment)
    {
        var controller = Controller(store);
        var result = await controller.Stage(new(assignment, false, "environment"), default);
        var ticket = Assert.IsType<OneTimeSecretTicketDto>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.DoesNotContain(assignment, JsonSerializer.Serialize(ticket));
        Assert.Null(await store.PeekAsync(Owner, ticket.Token, default));
        Assert.Null(await store.ConsumeEnvironmentAsync("different-owner", ticket.Token, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OperationInput.TakeAsync(store, Owner, "databases.create", "password", ticket.Token, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OperationInput.TakeAsync(store, Owner, "applications.configure", "environment", ticket.Token, default));
        var (value, next) = await OperationInput.TakeAsync(store, Owner, "applications.install", "environment", ticket.Token, default);
        Assert.Equal(assignment, value);
        Assert.NotEqual(ticket.Token, next.Token);
        Assert.Null(await store.ConsumeEnvironmentAsync(Owner, ticket.Token, default));
        Assert.Null(await store.ConsumeAsync(Owner, next.Token, default));
        Assert.Equal(assignment, await store.ConsumeEnvironmentAsync(Owner, next.Token, default));
        Assert.Null(await store.ConsumeEnvironmentAsync(Owner, next.Token, default));
    }

    [Fact]
    public async Task LegacyEnvironmentAndJsonConfigurationTicketsRemainUsable()
    {
        var store = new MemoryOneTimeSecretStore();
        const string legacy = "APP_MODE=development";
        var ticket = await store.StoreAsync(Owner, legacy, default);
        var (value, _) = await OperationInput.TakeAsync(store, Owner, "containers.create", "environment", ticket.Token, default);
        Assert.Equal(legacy, value);
        const string json = """{"environment":{"set":{"K":"V"}}}""";
        var config = await store.StoreAsync(Owner, json, default);
        var patch = await OperationInput.TakeAsync(store, Owner, "applications.configure", "environment", config.Token, default);
        Assert.Equal(json, patch.Value);
    }

    [Fact]
    public async Task DefaultStagingRetainsTheMinimumAndRejectsUnknownKinds()
    {
        var controller = Controller(new MemoryOneTimeSecretStore());
        Assert.IsNotType<OkObjectResult>(await controller.Stage(new("BOX_CAPACITY=25", false), default));
        Assert.IsType<OkObjectResult>(await controller.Stage(new(new string('x', 16), false), default));
        Assert.IsType<OkObjectResult>(await controller.Stage(new(null, true), default));
        Assert.IsNotType<OkObjectResult>(await controller.Stage(new("X=y", true, "environment"), default));
        Assert.IsNotType<OkObjectResult>(await controller.Stage(new(new string('x', 18), false, "unknown"), default));
        Assert.IsNotType<OkObjectResult>(await controller.Stage(new("X="+new string('x', 65535), false, "environment"), default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("invalid")]
    [InlineData("=2")]
    [InlineData("1INVALID=X")]
    [InlineData("X=1\ninvalid")]
    [InlineData("X=2\0")]
    [InlineData("X=2\rY=3")]
    public async Task InvalidAssignmentsAreRejectedBeforeStaging(string? input)
    {
        var result = await Controller(new MemoryOneTimeSecretStore()).Stage(new(input, false, "environment"), default);
        Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.IsNotType<OkObjectResult>(result);
    }

    [Fact]
    public async Task EnvironmentTicketExpiresAtFiveMinutes()
    {
        var clock = new Clock();
        var store = new MemoryOneTimeSecretStore(clock);
        var ticket = await store.StoreEnvironmentAsync(Owner, "X=1", default);
        Assert.Equal(clock.Now.AddMinutes(5), ticket.ExpiresAtUtc);
        clock.Now = ticket.ExpiresAtUtc;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OperationInput.TakeAsync(store, Owner, "containers.create", "environment", ticket.Token, default));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [NativeEnvironmentValkeyFact]
    public async Task RealValkeyPreservesTypedInputAcrossIndependentConnections()
    {
        var path = Environment.GetEnvironmentVariable("WHALEDECK_QA_ENVIRONMENT_SOCKET")!;
        Assert.Matches(@"\A/tmp/wd-env-[0-9a-f]{16}/s\.sock\z", path);
        var options = new ConfigurationOptions { AbortOnConnectFail = true, ConnectTimeout = 5000, AsyncTimeout = 5000 };
        options.EndPoints.Add(new UnixDomainSocketEndPoint(path));
        using var first = await ConnectionMultiplexer.ConnectAsync(options);
        using var second = await ConnectionMultiplexer.ConnectAsync(options);
        var api = new ValkeyOneTimeSecretStore(first);
        var worker = new ValkeyOneTimeSecretStore(second);
        await CheckAsync(api, "BOX_CAPACITY=25");
        var result = await Controller(api).Stage(new("BOX_CAPACITY=1", false, "environment"), default);
        var ticket = Assert.IsType<OneTimeSecretTicketDto>(Assert.IsType<OkObjectResult>(result).Value);
        var ownerHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Owner)));
        var ttl = await second.GetDatabase().KeyTimeToLiveAsync($"whaledeck:environment:{ownerHash}:{ticket.Token}");
        Assert.InRange(ttl?.TotalSeconds ?? 0, 1, 300);
        var (value, successor) = await OperationInput.TakeAsync(worker, Owner, "applications.install", "environment", ticket.Token, default);
        Assert.Equal("BOX_CAPACITY=1", value);
        Assert.Null(await api.ConsumeEnvironmentAsync(Owner, ticket.Token, default));
        Assert.Null(await api.ConsumeAsync(Owner, successor.Token, default));
        Assert.Equal(value, await api.ConsumeEnvironmentAsync(Owner, successor.Token, default));
    }
}

public sealed class NativeEnvironmentValkeyFactAttribute : FactAttribute
{
    public NativeEnvironmentValkeyFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_QA_ENVIRONMENT_SOCKET")))
            Skip = "Requires the isolated Valkey instance from validate_environment_input.py.";
    }
}
