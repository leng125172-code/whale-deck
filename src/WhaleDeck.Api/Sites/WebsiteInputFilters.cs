using System.Text.Json;
using System.Security.Cryptography;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace WhaleDeck.Api.Sites;

/// <summary>Reject ambiguous duplicate JSON, including differently cased keys, before model binding.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class WebsiteJsonInputAttribute : Attribute, IAsyncResourceFilter
{
    public const int MaximumBytes = 65536;
    public int LimitBytes { get; set; } = MaximumBytes;
    public string[]? AllowedProperties { get; set; }
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) { await next(); return; }
        if (!request.HasJsonContentType()) { context.Result = Invalid(StatusCodes.Status415UnsupportedMediaType); return; }
        if (LimitBytes is < 1 or > 2 * 1024 * 1024) throw new InvalidOperationException("Invalid website input budget.");
        if (request.ContentLength > LimitBytes) { context.Result = Invalid(StatusCodes.Status413PayloadTooLarge); return; }
        var bytes = new byte[LimitBytes + 1];
        var original = request.Body;
        try
        {
            var count = await original.ReadAtLeastAsync(bytes, bytes.Length, false, context.HttpContext.RequestAborted);
            if (count > LimitBytes) { context.Result = Invalid(StatusCodes.Status413PayloadTooLarge); return; }
            try
            {
                using var document = JsonDocument.Parse(bytes.AsMemory(0, count), new() { MaxDepth = 8 });
                if (document.RootElement.ValueKind != JsonValueKind.Object || !Unique(document.RootElement))
                { context.Result = Invalid(StatusCodes.Status400BadRequest); return; }
                if (AllowedProperties is not null && document.RootElement.EnumerateObject().Any(property =>
                        !AllowedProperties.Contains(property.Name, StringComparer.OrdinalIgnoreCase)))
                { context.Result = Invalid(StatusCodes.Status400BadRequest); return; }
            }
            catch (JsonException) { context.Result = Invalid(StatusCodes.Status400BadRequest); return; }
            // Keep private-key request bodies in bounded memory; EnableBuffering can spill them to disk.
            await using var buffered = new MemoryStream(bytes, 0, count, writable: false);
            request.Body = buffered;
            await next();
        }
        finally { request.Body = original; CryptographicOperations.ZeroMemory(bytes); }
    }

    private static bool Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
                if (!names.Add(property.Name) || !Unique(property.Value)) return false;
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) if (!Unique(item)) return false;
        return true;
    }
    private static ObjectResult Invalid(int status) => new(new ProblemDetails
        { Status = status, Title = "The website request is invalid.", Extensions = { ["code"] = "WEBSITE_REQUEST_INVALID" } }) { StatusCode = status };
}

/// <summary>The website transport exposes no Agent status details or internal paths.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed partial class WebsiteRpcErrorsAttribute : ExceptionFilterAttribute
{
    [LoggerMessage(1843, LogLevel.Warning, "Website operation {Operation} failed with RPC status {StatusCode}. Trace {TraceId}")]
    private static partial void Report(ILogger logger, string operation, string statusCode, string traceId);

    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not RpcException failure || context.HttpContext.RequestAborted.IsCancellationRequested) return;
        var trace = context.HttpContext.TraceIdentifier;
        var action = context.ActionDescriptor is Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor descriptor
            ? descriptor.ControllerName + "." + descriptor.ActionName : "Website";
        if (failure.Data["WebsitePolicyStage"] is string stage &&
            stage is "Capabilities" or "CapabilityCheck" or "GetBinding" or "BindingCheck" or "ReadTraffic" or "TrafficReceipt")
            action += "." + stage;
        // Never log the RPC exception, its metadata, or user-supplied route values.
        Report(context.HttpContext.RequestServices.GetRequiredService<ILogger<WebsiteRpcErrorsAttribute>>(),
            action, failure.StatusCode.ToString(), trace);
        context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status503ServiceUnavailable,
            Title = "The website runtime is unavailable.", Extensions = { ["code"] = "WEBSITE_RUNTIME_UNAVAILABLE", ["traceId"] = trace } })
            { StatusCode = StatusCodes.Status503ServiceUnavailable };
        context.ExceptionHandled = true;
    }
}
