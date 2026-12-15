using System.Globalization;

if (args is ["--health"])
{
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
    return await client.GetStringAsync("http://127.0.0.1:8080/healthz") == "ok" ? 0 : 1;
}

static int Count(string? text) =>
    text is { Length: >= 1 and <= 6 } && text[0] != '0' && text.All(char.IsAsciiDigit)
        ? int.Parse(text, CultureInfo.InvariantCulture) : 0;

var capacity = Count(Environment.GetEnvironmentVariable("BOX_CAPACITY") ?? "12");
if (capacity == 0) return 2;
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.ListenAnyIP(8080);
});
var app = builder.Build();
app.MapGet("/healthz", () => Results.Text("ok"));
app.MapGet("/", () => Results.File("/app/public/index.html", "text/html; charset=utf-8"));
app.MapGet("/app.js", () => Results.File("/app/public/app.js", "text/javascript; charset=utf-8"));
app.MapGet("/app.css", () => Results.File("/app/public/app.css", "text/css; charset=utf-8"));
app.MapGet("/api/packing", (HttpContext context) =>
{
    var query = context.Request.QueryString.Value;
    var pieces = query is not null && query.StartsWith("?pieces=", StringComparison.Ordinal) ? Count(query[8..]) : 0;
    if (pieces == 0) return Results.Json(new { error = "invalid_quantity" }, statusCode: 400);
    return Results.Json(new
    {
        runtime = ".NET / C#", pieces, capacity, boxes = (pieces + capacity - 1) / capacity,
        lastBox = (pieces - 1) % capacity + 1
    });
});
await app.RunAsync();
return 0;
