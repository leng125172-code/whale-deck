using System.Text.RegularExpressions;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public static partial class OperationInput
{
    public static bool IsEnvironment(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 65536 || input.Contains('\0')) return false;
        foreach (var line in input.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            if (separator is < 1 or > 128 || line.Contains('\r') || !Variable().IsMatch(line[..separator])) return false;
        }
        return true;
    }

    public static async Task<(string Value, OneTimeSecretTicketDto Successor)> TakeAsync(IOneTimeSecretStore store,
        string subject, string jobType, string target, string ticket, CancellationToken ct)
    {
        if (target is not ("password" or "environment")) throw new InvalidOperationException("Unsupported input type.");
        var assignments = target == "environment" && jobType is "applications.install" or "containers.create";
        var value = assignments ? await store.ConsumeEnvironmentAsync(subject, ticket, ct) : null;
        // Older clients issued ordinary tickets. Configuration edits use JSON and still take that path.
        value ??= await store.ConsumeAsync(subject, ticket, ct)
            ?? throw new InvalidOperationException("The input ticket is unavailable for this operation.");
        if (assignments && !IsEnvironment(value)) throw new InvalidOperationException("Invalid environment assignments.");
        var successor = assignments
            ? await store.StoreEnvironmentAsync(subject, value, ct)
            : await store.StoreAsync(subject, value, ct);
        return (value, successor);
    }

    [GeneratedRegex(@"\A[A-Z_][A-Z0-9_]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
}
