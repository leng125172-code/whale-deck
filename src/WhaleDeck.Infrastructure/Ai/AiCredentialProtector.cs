using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Ai;

public sealed class AiCredentialProtector(IDataProtectionProvider provider) : IAiCredentialProtector
{
    public byte[] Protect(AiCredentialBinding binding, AiCredentialInput input)
    {
        AiProviderRules.ValidateCredential(binding.Authentication, input);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(input);
        try { return Scoped(binding).Protect(bytes); }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { throw new InvalidOperationException("AI_PROVIDER_CREDENTIAL_UNAVAILABLE"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public string State(AiCredentialBinding binding, byte[]? protectedValue)
    {
        if (protectedValue is null) return binding.Authentication == "external" ? "external" : binding.Authentication == "none" ? "not-required" : "not-configured";
        byte[]? plaintext = null;
        try
        {
            plaintext = Scoped(binding).Unprotect(protectedValue);
            if (plaintext.Length > AiProviderRules.MaximumCredentialBytes) return "unknown";
            var input = JsonSerializer.Deserialize<AiCredentialInput>(plaintext) ?? throw AiProviderRules.Invalid();
            AiProviderRules.ValidateCredential(binding.Authentication, input); return "configured";
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { return "unknown"; }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }
    private IDataProtector Scoped(AiCredentialBinding binding) => provider.CreateProtector("WhaleDeck.AiCredential.v1",
        binding.Owner, binding.ConnectionId.ToString("D"), binding.Kind, binding.Protocol, binding.BaseUrl ?? "", binding.Authentication);
}
