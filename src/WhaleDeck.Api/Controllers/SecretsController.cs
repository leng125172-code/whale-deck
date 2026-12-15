using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Authorize(Policy = "Administrator")]
[Route("api/v1/secrets")]
public sealed class SecretsController(IOneTimeSecretStore secrets) : ControllerBase
{
    [HttpPost("stage")]
    public async Task<IActionResult> Stage([FromBody] StageSecretRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        if (request.Kind == "environment")
        {
            if (request.Generate || !OperationInput.IsEnvironment(request.Value))
                return ValidationProblem("请按每行 KEY=value 的格式填写环境变量，总长度不能超过 65536 个字符。");
            return Ok(await secrets.StoreEnvironmentAsync(User.RequireSubject(), request.Value!, cancellationToken));
        }
        if (request.Kind is not null) return BadRequest();
        var value = request.Generate
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
            : request.Value;
        if (string.IsNullOrWhiteSpace(value) || value.Length is < 16 or > 65_536)
            return ValidationProblem("A staged secret must contain between 16 and 65536 characters.");
        return Ok(await secrets.StoreAsync(User.RequireSubject(), value, cancellationToken));
    }

    [HttpPost("consume")]
    public async Task<IActionResult> Consume([FromBody] ConsumeSecretRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        var value = await secrets.ConsumeAsync(User.RequireSubject(), request.Token, cancellationToken);
        return value is null ? NotFound() : Ok(new { value });
    }

    public sealed record ConsumeSecretRequest(string Token);
    public sealed record StageSecretRequest(string? Value, bool Generate, string? Kind = null);
}
