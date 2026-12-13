using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace WhaleDeck.Api.Sites;

/// <summary>Reject ambiguous duplicate JSON, including differently cased keys, before model binding.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class WebsiteJsonInputAttribute : Attribute, IAsyncResourceFilter
{
    public const int MaximumBytes = 65536;
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) { await next(); return; }
        if (!request.HasJsonContentType()) { context.Result = Invalid(StatusCodes.Status415UnsupportedMediaType); return; }
        if (request.ContentLength > MaximumBytes) { context.Result = Invalid(StatusCodes.Status413PayloadTooLarge); return; }
        request.EnableBuffering(MaximumBytes + 1, MaximumBytes + 1);
        var bytes = new byte[MaximumBytes + 1];
        var count = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, context.HttpContext.RequestAborted);
        request.Body.Position = 0;
        if (count > MaximumBytes) { context.Result = Invalid(StatusCodes.Status413PayloadTooLarge); return; }
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(0, count), new() { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !Unique(document.RootElement))
            { context.Result = Invalid(StatusCodes.Status400BadRequest); return; }
        }
        catch (JsonException) { context.Result = Invalid(StatusCodes.Status400BadRequest); return; }
        await next();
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
public sealed class WebsiteRpcErrorsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not RpcException || context.HttpContext.RequestAborted.IsCancellationRequested) return;
        context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status503ServiceUnavailable,
            Title = "The website runtime is unavailable.", Extensions = { ["code"] = "WEBSITE_RUNTIME_UNAVAILABLE" } })
            { StatusCode = StatusCodes.Status503ServiceUnavailable };
        context.ExceptionHandled = true;
    }
}
