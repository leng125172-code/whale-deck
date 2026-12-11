using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Ai;

namespace WhaleDeck.IntegrationTests;

public sealed class AiProviderRegistryTests
{
    internal static SaveAiProviderRegistry Graph()
    {
        var provider = Guid.NewGuid(); var connection = Guid.NewGuid(); var model = Guid.NewGuid();
        return new(0, [new(provider, "My provider", true, 0)],
            [new(connection, provider, "Connection", "http", "chat-completions", "https://models.example.invalid/v1", "bearer", true, 30, 2)],
            [new(model, connection, "Display name", "actual-wire-model", true, ["chat", "streaming"])],
            [new("chat", model, 8192, 1024)], [], []);
    }

    [Fact]
    public void RegistryFreezesNestedArraysAndKeepsWireIdentityIndependentFromDisplayNamesAndClaims()
    {
        var input = Graph(); var frozen = AiProviderRules.Freeze(input); AiProviderRules.Validate(frozen);
        input.Models[0].DeclaredCapabilities[0] = "tools"; input.Providers[0] = input.Providers[0] with { Name = "Changed" };
        Assert.Equal("chat", frozen.Models[0].DeclaredCapabilities[0]); Assert.Equal("My provider", frozen.Providers[0].Name);
        Assert.Equal("actual-wire-model", frozen.Models[0].WireModelId);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)AiProviderRules.Capabilities)[0] = "verified");
        AiProviderRules.Validate(frozen with { Connections = [frozen.Connections[0] with { Enabled = false }] });
    }

    [Fact]
    public void RegistryRejectsDanglingCrossKindReferencesUnknownCapabilitiesAndAmbiguousBudgets()
    {
        var graph = Graph();
        foreach (var command in new[]
        {
            graph with { ExpectedVersion = long.MaxValue }, graph with { Providers = [] },
            graph with { Models = [graph.Models[0] with { Id = graph.Providers[0].Id }] },
            graph with { Models = [graph.Models[0] with { ConnectionId = Guid.NewGuid() }] },
            graph with { Models = [graph.Models[0] with { DeclaredCapabilities = ["verified"] }] },
            graph with { Purposes = [graph.Purposes[0] with { OutputTokens = 8192 }] },
            graph with { Purposes = [graph.Purposes[0], graph.Purposes[0]] },
            graph with { ConfirmedRemovedIds = [Guid.Empty] }
        }) Assert.Throws<ArgumentException>(() => AiProviderRules.Validate(AiProviderRules.Freeze(command)));
        Assert.Throws<ArgumentException>(() => AiProviderRules.Freeze(graph with { Providers = new AiProviderDraft[17] }));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => AiProviderRules.Validate(graph, cancel.Token));
    }

    [Fact]
    public void EndpointSyntaxRejectsEmbeddedSecretsFragmentsQueriesAndUnapprovedAnonymousPublicConnections()
    {
        var graph = Graph();
        foreach (var url in new[] { "http://api.example.invalid", "https://key@api.example.invalid", "https://api.example.invalid?key=secret",
            "https://api.example.invalid/#private", "https://localhost/v1", "https://api.example.invalid./v1", "https://api.example.invalid/\\private" })
            Assert.Throws<ArgumentException>(() => AiProviderRules.Validate(graph with { Connections = [graph.Connections[0] with { BaseUrl = url }] }));
        Assert.Throws<ArgumentException>(() => AiProviderRules.Validate(graph with { Connections = [graph.Connections[0] with { Authentication = "none" }] }));
        AiProviderRules.Validate(graph with { Connections = [graph.Connections[0] with { Kind = "local-http", BaseUrl = "http://127.0.0.1:23456/v1", Authentication = "none" }] });
    }

    [Fact]
    public void CredentialsAreRedactedBoundedAndRejectHeaderInjectionAndConflictingAuthenticationModes()
    {
        const string canary = "SYNTHETIC_CREDENTIAL_CANARY";
        var input = new AiCredentialInput(canary, []); AiProviderRules.ValidateCredential("bearer", input);
        Assert.DoesNotContain(canary, input.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(canary, new AiSecretHeader("x-api-key", canary).ToString(), StringComparison.Ordinal);
        foreach (var invalid in new[] { input with { Token = "a\r\nb" }, input with { Token = "a b" }, input with { Token = "" },
            input with { Token = new string('a', 8193) }, input with { Headers = [new("x-api-key", canary)] } })
            Assert.Throws<ArgumentException>(() => AiProviderRules.ValidateCredential("bearer", invalid));
        foreach (var invalid in new[] { new AiCredentialInput(null, [new("Host", canary)]), new(null, [new("Cookie", canary)]),
            new(null, [new("X-Forwarded-Host", canary)]), new(null, [new("X-Original-URL", canary)]),
            new(null, [new("x-api-key", "a\r\nb")]), new(null, [new("x-api-key", canary), new("X-API-KEY", canary)]) })
            Assert.Throws<ArgumentException>(() => AiProviderRules.ValidateCredential("headers", invalid));
        AiProviderRules.ValidateCredential("headers", new(null, [new("x-api-key", canary)]));
    }

    [Fact]
    public void RealDataProtectionBindsOwnerConnectionProtocolAndDestinationAndReturnsUnknownAfterTamperingOrKeyLoss()
    {
        var protector = new AiCredentialProtector(new EphemeralDataProtectionProvider());
        var binding = AiProviderRegistryService.Binding("owner", Graph().Connections[0]);
        var encrypted = protector.Protect(binding, new("SYNTHETIC_BOUND_SECRET", []));
        Assert.Equal("configured", protector.State(binding, encrypted));
        foreach (var foreign in new[] { binding with { Owner = "peer" }, binding with { ConnectionId = Guid.NewGuid() },
            binding with { Protocol = "responses" }, binding with { BaseUrl = "https://other.example.invalid/v1" }, binding with { Authentication = "headers" } })
            Assert.Equal("unknown", protector.State(foreign, encrypted));
        Assert.Equal("unknown", new AiCredentialProtector(new EphemeralDataProtectionProvider()).State(binding, encrypted));
        encrypted[^1] ^= 1; Assert.Equal("unknown", protector.State(binding, encrypted));
        Assert.Equal("not-configured", protector.State(binding, null));
    }
}
