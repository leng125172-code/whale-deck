using System.Net;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

public static class AiProviderRules
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumCredentialBytes = 32 * 1024;
    public static readonly IReadOnlyList<string> Capabilities = Array.AsReadOnly<string>(["chat", "text", "responses", "streaming", "cancel", "structured-output", "tools", "vision", "embedding", "tts", "stt", "image", "tokenizer", "sampling", "reasoning"]);
    public static readonly IReadOnlyList<string> Purposes = Array.AsReadOnly<string>(["chat", "whisper", "sleepTalk", "summary", "translation", "vision", "embedding", "image", "tts", "stt", "motion"]);

    public static SaveAiProviderRegistry Freeze(SaveAiProviderRegistry command)
    {
        if (command is null || command.Providers is not { Length: <= 16 } || command.Connections is not { Length: <= 32 } ||
            command.Models is not { Length: <= 256 } || command.Purposes is not { Length: <= 11 } ||
            command.ConfirmedRemovedIds is not { Length: <= 304 } || command.ConfirmedRemovedPurposes is not { Length: <= 11 } ||
            command.Models.Any(item => item is null || item.DeclaredCapabilities is not { Length: <= 16 })) throw Invalid();
        return command with { Providers = command.Providers.ToArray(), Connections = command.Connections.ToArray(),
            Models = command.Models.Select(item => item with { DeclaredCapabilities = item.DeclaredCapabilities.ToArray() }).ToArray(),
            Purposes = command.Purposes.ToArray(), ConfirmedRemovedIds = command.ConfirmedRemovedIds.ToArray(),
            ConfirmedRemovedPurposes = command.ConfirmedRemovedPurposes.ToArray() };
    }

    public static void Validate(SaveAiProviderRegistry command, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (command.ExpectedVersion is < 0 or long.MaxValue) throw Invalid();
        var ids = new HashSet<Guid>();
        foreach (var provider in command.Providers)
        {
            token.ThrowIfCancellationRequested(); if (provider is null) throw Invalid();
            Id(provider.Id); Text(provider.Name, 120); if (provider.Order is < 0 or > 999) throw Invalid();
        }
        foreach (var connection in command.Connections)
        {
            token.ThrowIfCancellationRequested(); if (connection is null) throw Invalid();
            Id(connection.Id); Text(connection.Name, 120);
            if (!command.Providers.Any(item => item.Id == connection.ProviderId) || connection.TimeoutSeconds is < 1 or > 120 ||
                connection.Concurrency is < 1 or > 16 || connection.Kind is not ("http" or "local-http" or "cli") ||
                connection.Protocol is not ("chat-completions" or "text-completions" or "responses" or "anthropic" or "gemini" or "cli") ||
                connection.Authentication is not ("bearer" or "headers" or "none" or "external")) throw Invalid();
            if (connection.Kind == "cli")
            {
                if (connection.Protocol != "cli" || connection.Authentication != "external" || connection.BaseUrl is not null) throw Invalid();
            }
            else
            {
                if (connection.Protocol == "cli" || connection.Authentication == "external" ||
                    connection.Authentication == "none" && connection.Kind != "local-http") throw Invalid();
                Endpoint(connection.BaseUrl, connection.Kind == "local-http");
            }
        }
        foreach (var model in command.Models)
        {
            token.ThrowIfCancellationRequested(); if (model is null) throw Invalid();
            Id(model.Id); Text(model.Name, 120); Text(model.WireModelId, 256);
            if (!command.Connections.Any(item => item.Id == model.ConnectionId) || model.DeclaredCapabilities is not { Length: <= 16 } ||
                model.DeclaredCapabilities.Any(item => !Capabilities.Contains(item, StringComparer.Ordinal)) ||
                model.DeclaredCapabilities.Distinct(StringComparer.Ordinal).Count() != model.DeclaredCapabilities.Length) throw Invalid();
        }
        var purposes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in command.Purposes)
        {
            token.ThrowIfCancellationRequested();
            if (binding is null || !Purposes.Contains(binding.Purpose, StringComparer.Ordinal) || !purposes.Add(binding.Purpose) ||
                !command.Models.Any(item => item.Id == binding.ModelId) || binding.ContextTokens is < 2 or > 2000000 ||
                binding.OutputTokens is < 1 or > 1000000 || binding.OutputTokens >= binding.ContextTokens) throw Invalid();
        }
        if (command.ConfirmedRemovedIds.Any(item => item == Guid.Empty) ||
            command.ConfirmedRemovedIds.Distinct().Count() != command.ConfirmedRemovedIds.Length ||
            command.ConfirmedRemovedPurposes.Any(item => !Purposes.Contains(item, StringComparer.Ordinal)) ||
            command.ConfirmedRemovedPurposes.Distinct(StringComparer.Ordinal).Count() != command.ConfirmedRemovedPurposes.Length) throw Invalid();
        if (JsonSerializer.SerializeToUtf8Bytes(command).Length > MaximumBytes) throw Limit();
        void Id(Guid id) { if (id == Guid.Empty || !ids.Add(id)) throw Invalid(); }
    }

    public static AiCredentialInput Freeze(AiCredentialInput input)
    {
        if (input.Headers is not { Length: <= 8 }) throw Invalid();
        return input with { Headers = input.Headers.ToArray() };
    }
    public static void ValidateCredential(string authentication, AiCredentialInput input)
    {
        if (input.Headers is not { Length: <= 8 }) throw Invalid();
        if (authentication == "bearer")
        {
            Text(input.Token!, 8192); if (input.Headers.Length != 0 || input.Token!.Any(char.IsWhiteSpace)) throw Invalid();
        }
        else if (authentication == "headers")
        {
            if (input.Token is not null || input.Headers.Length == 0) throw Invalid();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in input.Headers)
            {
                if (header is null) throw Invalid(); Text(header.Name, 64); Text(header.Value, 8192);
                if (!names.Add(header.Name) || !header.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
                    header.Name.StartsWith("x-forwarded-", StringComparison.OrdinalIgnoreCase) ||
                    header.Name.Equals("x-original-url", StringComparison.OrdinalIgnoreCase) || header.Name.Equals("x-rewrite-url", StringComparison.OrdinalIgnoreCase) ||
                    !(header.Name.Equals("api-key", StringComparison.OrdinalIgnoreCase) || header.Name.StartsWith("x-", StringComparison.OrdinalIgnoreCase))) throw Invalid();
            }
        }
        else throw Invalid();
        if (JsonSerializer.SerializeToUtf8Bytes(input).Length > MaximumCredentialBytes) throw Limit();
    }
    private static void Endpoint(string? text, bool local)
    {
        Text(text!, 2048);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.OriginalString != text ||
            uri.Scheme != (local ? "http" : "https") && !(local && uri.Scheme == "https") ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host.EndsWith('.') || uri.Host.Contains('%', StringComparison.Ordinal) || uri.Port == 0 ||
            text!.Contains('\\', StringComparison.Ordinal) || text.Any(char.IsWhiteSpace)) throw Invalid();
        if (!local && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Contains('.', StringComparison.Ordinal) || IPAddress.TryParse(uri.Host, out _))) throw Invalid();
    }
    private static void Text(string value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || Encoding.UTF8.GetByteCount(value) > maximum || value.Any(char.IsControl)) throw Invalid();
        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i])) continue;
            if (!char.IsHighSurrogate(value[i]) || ++i >= value.Length || !char.IsLowSurrogate(value[i])) throw Invalid();
        }
    }
    public static ArgumentException Invalid() => new("AI_PROVIDER_INVALID");
    public static ArgumentException Limit() => new("AI_PROVIDER_LIMIT");
    public static InvalidOperationException Changed() => new("AI_PROVIDER_CHANGED");
}
