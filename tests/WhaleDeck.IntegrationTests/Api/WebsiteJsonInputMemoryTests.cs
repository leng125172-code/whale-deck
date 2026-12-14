using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using WhaleDeck.Api.Sites;

namespace WhaleDeck.IntegrationTests.Api;

public sealed class WebsiteJsonInputMemoryTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("duplicate")]
    [InlineData("oversized")]
    public async Task BodiesStayInBoundedMemoryAndTheOriginalStreamIsRestored(string mode)
    {
        var text = mode switch { "valid" => "{\"privateKeyPem\":\"synthetic-key\"}",
            "duplicate" => "{\"privateKeyPem\":\"synthetic-key\",\"PrivateKeyPem\":\"other\"}", _ => new string('x', 257) };
        var http = new DefaultHttpContext();
        http.Request.Method = "PUT"; http.Request.ContentType = "application/json";
        var original = new MemoryStream(Encoding.UTF8.GetBytes(text)); http.Request.Body = original;
        var context = new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new List<IValueProviderFactory>());
        MemoryStream? buffered = null; var called = false;
        await new WebsiteJsonInputAttribute { LimitBytes = 256 }.OnResourceExecutionAsync(context, async () =>
        {
            called = true;
            var memory = Assert.IsType<MemoryStream>(http.Request.Body); buffered = memory;
            Assert.NotSame(original, memory); Assert.False(memory.CanWrite);
            Assert.False(memory.TryGetBuffer(out _));
            using var reader = new StreamReader(memory, leaveOpen: true);
            Assert.Equal(text, await reader.ReadToEndAsync());
            return new ResourceExecutedContext(context, context.Filters);
        });
        Assert.Same(original, http.Request.Body);
        if (mode == "valid")
        { Assert.True(called); Assert.NotNull(buffered); Assert.False(buffered.CanRead); }
        else
        { Assert.False(called); Assert.Equal(mode == "oversized" ? 413 : 400, Assert.IsType<ObjectResult>(context.Result).StatusCode); }
    }
}
